using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Windows.UI;

namespace TinyClips.Core.Editing;

/// <summary>One per app. Only publish validated recipes after replacing the file successfully.</summary>
public sealed partial class ScreenshotLookCatalog(string path)
{
    private sealed record Catalog(int Version, ImmutableArray<ScreenshotLook> Looks);

    private readonly Lock _gate = new();
    private const int Version = 2;
    private static readonly JsonTypeInfo<Catalog> Json = CreateJson();

    private static JsonTypeInfo<Catalog> CreateJson()
    {
        // WinRT colors have an explicit converter. Reused geometry structs have parameterless
        // constructors: require all their fields too, and exclude derived properties like Preset.
        var options = new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new ArgbConverter(), new JsonStringEnumConverter<LookBackdrop>(allowIntegerValues: false) },
            TypeInfoResolver = LookJsonContext.Default.WithAddedModifier(info =>
            {
                if (info.Kind != JsonTypeInfoKind.Object) return;
                for (var i = info.Properties.Count - 1; i >= 0; i--)
                {
                    var property = info.Properties[i];
                    if (property.Set is null) info.Properties.RemoveAt(i);
                    else if (info.Type.IsValueType) property.IsRequired = true;
                }
            }),
        };
        options.MakeReadOnly();
        return (JsonTypeInfo<Catalog>)options.GetTypeInfo(typeof(Catalog));
    }

    public ImmutableArray<ScreenshotLook> Looks { get; private set; } = [];
    public event EventHandler? Changed;

    internal static string EncodeToolDefaults(ScreenshotLookTools tools)
    {
        if (!tools.IsValid) throw new InvalidDataException("The default annotation settings contain unsupported values.");
        return JsonSerializer.Serialize(tools, (JsonTypeInfo<ScreenshotLookTools>)Json.Options.GetTypeInfo(typeof(ScreenshotLookTools)));
    }

    internal static ScreenshotLookTools DecodeToolDefaults(string text)
    {
        try
        {
            var tools = JsonSerializer.Deserialize(text, (JsonTypeInfo<ScreenshotLookTools>)Json.Options.GetTypeInfo(typeof(ScreenshotLookTools)));
            return tools is { IsValid: true } ? tools : throw new InvalidDataException("The default annotation settings are invalid.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The default annotation settings could not be read.", ex);
        }
    }

    public void Reload()
    {
        lock (_gate)
        {
            var saved = Read();
            if (Looks.SequenceEqual(saved)) return;
            Looks = saved;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public ScreenshotLook Create(string name, ScreenshotLookStyle style)
    {
        var look = new ScreenshotLook(Guid.NewGuid(), name.Trim(), style);
        Commit(looks => looks.Add(look));
        return look;
    }

    public void Rename(ScreenshotLook look, string name) =>
        SaveEdit(look, name, look.Style);

    public void Update(ScreenshotLook look, ScreenshotLookStyle style) =>
        SaveEdit(look, look.Name, style);

    public void SaveEdit(ScreenshotLook look, string name, ScreenshotLookStyle style) =>
        Commit(looks => looks.SetItem(IndexOf(looks, look), look with { Name = name.Trim(), Style = style }));

    public void Delete(ScreenshotLook look) => Commit(looks => looks.RemoveAt(IndexOf(looks, look)));

    /// <summary>Saves a copy named "{name} copy", "{name} copy 2" and so on, whichever is free.</summary>
    public ScreenshotLook Duplicate(ScreenshotLook look)
    {
        ScreenshotLook? copy = null;
        Commit(looks =>
        {
            IndexOf(looks, look);
            copy = look with { Id = Guid.NewGuid(), Name = CopyName(look.Name, looks.Select(saved => saved.Name)) };
            return looks.Add(copy);
        });
        return copy!;
    }

    internal static string CopyName(string name, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase) { "Custom" };
        var candidate = $"{name} copy";
        for (var number = 2; used.Contains(candidate); number++)
            candidate = $"{name} copy {number}";
        return candidate;
    }

    private static int IndexOf(ImmutableArray<ScreenshotLook> looks, ScreenshotLook look)
    {
        var index = looks.IndexOf(look);
        return index >= 0 ? index : throw new InvalidDataException("This style has changed. Reopen Styles and try again.");
    }

    private void Commit(Func<ImmutableArray<ScreenshotLook>, ImmutableArray<ScreenshotLook>> edit)
    {
        lock (_gate)
        {
            // Never repair an unreadable, newer or externally replaced file by writing a stale list.
            if (!Read().SequenceEqual(Looks))
                throw new InvalidDataException("Saved styles have changed. Reopen Styles and try again.");
            var next = edit(Looks);
            Validate(next);
            if (next.SequenceEqual(Looks)) return;

            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Catalog(Version, next), Json);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var staged = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(staged, bytes);
                File.Move(staged, path, overwrite: true);
            }
            finally
            {
                File.Delete(staged);
            }
            Looks = next;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private ImmutableArray<ScreenshotLook> Read()
    {
        try
        {
            using var input = File.OpenRead(path);
            var file = JsonSerializer.Deserialize(input, Json);
            if (file is null || file.Version != Version)
                throw new InvalidDataException("This version of Tiny Clips cannot read the saved styles.");
            Validate(file.Looks);
            return file.Looks;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Saved styles are invalid or from a newer version. The file was not changed.", ex);
        }
    }

    private static void Validate(ImmutableArray<ScreenshotLook> looks)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Custom" };
        var ids = new HashSet<Guid>();
        foreach (var look in looks)
        {
            if (look is null || look.Id == Guid.Empty || !ids.Add(look.Id)
                || look.Style is not { IsValid: true })
                throw new InvalidDataException("A style has invalid or unsupported values.");
            if (string.IsNullOrWhiteSpace(look.Name) || look.Name.Trim() != look.Name || look.Name.Any(char.IsControl))
                throw new InvalidDataException("Enter a name on one line.");
            if (!names.Add(look.Name))
                throw new InvalidDataException("That style name is already in use. Choose another name.");
        }
    }

    private sealed class ArgbConverter : JsonConverter<Color>
    {
        public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var value = reader.GetUInt32();
            return Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }

        public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options) =>
            writer.WriteNumberValue((uint)(value.A << 24 | value.R << 16 | value.G << 8 | value.B));
    }

    [JsonSerializable(typeof(Catalog))]
    [JsonSerializable(typeof(ScreenshotLookTools))]
    private sealed partial class LookJsonContext : JsonSerializerContext;
}
