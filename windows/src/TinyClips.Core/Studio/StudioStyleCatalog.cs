using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TinyClips.Core.Services;

namespace TinyClips.Core.Studio;

/// <summary>A style in the local catalog. <see cref="Id"/> is assigned once and never changes.</summary>
public sealed record StudioSavedStyle(Guid Id, string Name, string? Description, StudioStyle Style)
{
    /// <summary>The id as the catalog file and the <c>studioDefaultStyleId</c> setting write it: a lowercase <c>D</c> format GUID.</summary>
    public string IdText => Id.ToString("D", CultureInfo.InvariantCulture);
}

public enum StudioStyleCatalogError
{
    /// <summary>A name or description that cannot be used. The message says why.</summary>
    Invalid,

    /// <summary>Another style already has the name, ignoring case.</summary>
    NameInUse,

    /// <summary>No style has the id.</summary>
    NotFound,

    /// <summary>The file on disk is not what the app last read.</summary>
    Changed,

    /// <summary>The file is unreadable, invalid or made by a newer version. It is never repaired by writing.</summary>
    Unreadable,

    /// <summary>The catalog could not be written because its folder or file is not writable.</summary>
    Unwritable,
}

/// <summary>A catalog operation that was refused. <see cref="Error"/> tells callers how to answer it.</summary>
public sealed class StudioStyleCatalogException(StudioStyleCatalogError error, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public StudioStyleCatalogError Error { get; } = error;
}

/// <summary>
/// The Studio styles saved on this machine (<c>StudioStyles.json</c>, docs/studio-style-format.md).
/// One per app. Reading never throws. A write validates the whole list, replaces the file atomically,
/// and is refused when the file is not what this catalog last read. An unreadable, newer or invalid
/// file is never repaired by writing.
/// </summary>
public sealed class StudioStyleCatalog(string path, ICaptureSettings? settings = null)
{
    public const int CurrentVersion = 1;
    public const string ChangedMessage = "Saved Studio styles have changed. Reopen Styles and try again.";
    private const string UnreadableMessage = "Saved Studio styles are unreadable or invalid. The file was not changed.";
    private const string NewerMessage = "Saved Studio styles were made by a newer version of Tiny Clips. The file was not changed.";
    private const string UnwritableMessage = "Saved Studio styles could not be written. Check that the folder is writable.";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record Snapshot(string? Text, ImmutableArray<StudioSavedStyle> Styles, StudioStyleCatalogException? Error);

    private readonly Lock _gate = new();
    private Snapshot? _snapshot;

    /// <summary>Raised after the catalog's styles or its error changed, outside any lock.</summary>
    public event EventHandler? Changed;

    /// <summary>The saved styles in file order. Empty when the file cannot be read; see <see cref="LoadError"/>.</summary>
    public ImmutableArray<StudioSavedStyle> Styles => Current().Styles;

    /// <summary>Why the file cannot be used, or null. While set, every write is refused.</summary>
    public string? LoadError => Current().Error?.Message;

    /// <summary>The style new recordings start from, or null for the built-in look: no default set, or a style that no longer exists.</summary>
    public StudioSavedStyle? DefaultStyle => Find(settings?.StudioDefaultStyleId);

    /// <summary>Reads the file again, for example after the user returns to the app. Never throws.</summary>
    public void Reload()
    {
        bool changed;
        lock (_gate)
        {
            var read = ReadSnapshot();
            changed = _snapshot is not null
                && (!string.Equals(_snapshot.Text, read.Text, StringComparison.Ordinal) || _snapshot.Error?.Message != read.Error?.Message);
            _snapshot = read;
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public StudioSavedStyle? Find(Guid id) => Styles.FirstOrDefault(style => style.Id == id);

    /// <summary>Finds a style by the id text of the file or the setting, in either case. Null when it is blank, malformed or gone.</summary>
    public StudioSavedStyle? Find(string? id) =>
        Guid.TryParse(id?.Trim(), out var guid) ? Find(guid) : null;

    public StudioSavedStyle? FindByName(string? name) =>
        name?.Trim() is { Length: > 0 } trimmed
            ? Styles.FirstOrDefault(style => string.Equals(style.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            : null;

    public StudioSavedStyle Create(string name, StudioStyle style, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        var created = new StudioSavedStyle(Guid.NewGuid(), name?.Trim() ?? string.Empty, NormalizeDescription(description), StudioStyleDraft.Normalize(style));
        Commit(styles => styles.Add(created));
        return created;
    }

    public StudioSavedStyle Rename(Guid id, string name)
    {
        var existing = Require(id);
        return Edit(id, name, existing.Description, existing.Style);
    }

    public StudioSavedStyle Update(Guid id, StudioStyle style)
    {
        var existing = Require(id);
        return Edit(id, existing.Name, existing.Description, style);
    }

    /// <summary>Replaces the name, description and style of one style. Its id stays.</summary>
    public StudioSavedStyle Edit(Guid id, string name, string? description, StudioStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        StudioSavedStyle? edited = null;
        Commit(styles =>
        {
            var index = IndexOf(styles, id);

            edited = new StudioSavedStyle(id, name?.Trim() ?? string.Empty, NormalizeDescription(description), StudioStyleDraft.Normalize(style));
            return styles.SetItem(index, edited);
        });
        return edited!;
    }

    /// <summary>Saves a copy named "X copy", then "X copy 2" and on, so the name is free.</summary>
    public StudioSavedStyle Duplicate(Guid id)
    {
        StudioSavedStyle? copy = null;
        Commit(styles =>
        {
            var original = styles.FirstOrDefault(candidate => candidate.Id == id) ?? throw NotFound();
            copy = original with { Id = Guid.NewGuid(), Name = UniqueCopyName(styles, original.Name) };
            return styles.Add(copy);
        });
        return copy!;
    }

    /// <summary>Deletes a style. When it is the default for new recordings, the default is cleared.</summary>
    public void Delete(Guid id)
    {
        Commit(
            styles => styles.RemoveAt(IndexOf(styles, id)),
            () =>
            {
                if (settings is not null && Guid.TryParse(settings.StudioDefaultStyleId, out var defaultId) && defaultId == id)
                {
                    settings.StudioDefaultStyleId = null;
                }
            });
    }

    /// <summary>Chooses the style new recordings start from, or the built-in look for null.</summary>
    public void SetDefault(Guid? id)
    {
        if (settings is null)
        {
            throw new InvalidOperationException("This catalog has no settings to keep a default in.");
        }

        if (id is { } styleId)
        {
            _ = Require(styleId);
        }

        var text = id?.ToString("D", CultureInfo.InvariantCulture);
        if (string.Equals(settings.StudioDefaultStyleId, text, StringComparison.Ordinal))
        {
            return;
        }

        settings.StudioDefaultStyleId = text;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Saves the style in <paramref name="fileText"/> under a new id. <paramref name="name"/> replaces the
    /// name in the file when it is given.
    /// </summary>
    /// <exception cref="StudioStyleInvalidException">The text is not a usable style file.</exception>
    public StudioSavedStyle Import(string fileText, string? name = null)
    {
        var content = StudioStyleFile.Read(fileText);
        return Create(string.IsNullOrWhiteSpace(name) ? content.Name : name, content.Style, content.Description);
    }

    /// <summary>The portable file text of a saved style.</summary>
    public string Export(Guid id)
    {
        var style = Require(id);
        return StudioStyleFile.Write(style.Name, style.Description, style.Style);
    }

    private StudioSavedStyle Require(Guid id) => Find(id) ?? throw NotFound();

    private static StudioStyleCatalogException NotFound() =>
        new(StudioStyleCatalogError.NotFound, "This style no longer exists. Reopen Styles and try again.");

    private static int IndexOf(ImmutableArray<StudioSavedStyle> styles, Guid id)
    {
        for (var i = 0; i < styles.Length; i++)
        {
            if (styles[i].Id == id)
            {
                return i;
            }
        }

        throw NotFound();
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static string UniqueCopyName(ImmutableArray<StudioSavedStyle> styles, string name)
    {
        for (var number = 1; ; number++)
        {
            var suffix = number == 1 ? " copy" : $" copy {number}";
            var stem = name;
            while (Length(stem) + suffix.Length > StudioStyleFile.MaxNameLength && stem.Length > 1)
            {
                stem = stem[..^1];
            }

            var candidate = stem.TrimEnd() + suffix;
            if (!styles.Any(style => string.Equals(style.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private static int Length(string value) => new StringInfo(value).LengthInTextElements;

    private Snapshot Current()
    {
        lock (_gate)
        {
            return _snapshot ??= ReadSnapshot();
        }
    }

    private void Commit(Func<ImmutableArray<StudioSavedStyle>, ImmutableArray<StudioSavedStyle>> edit, Action? written = null)
    {
        lock (_gate)
        {
            var known = _snapshot ??= ReadSnapshot();
            var onDisk = ReadSnapshot();
            if (onDisk.Error is { } error)
            {
                _snapshot = onDisk;
                throw error;
            }

            if (known.Error is not null || !string.Equals(known.Text, onDisk.Text, StringComparison.Ordinal))
            {
                _snapshot = onDisk;
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Changed, ChangedMessage);
            }

            var next = edit(onDisk.Styles);
            Validate(next);
            var text = Serialize(next);
            if (string.Equals(text, onDisk.Text, StringComparison.Ordinal))
            {
                return;
            }

            var staged = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                    File.WriteAllBytes(staged, new UTF8Encoding(false).GetBytes(text));
                    File.Move(staged, path, overwrite: true);
                }
                finally
                {
                    File.Delete(staged);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Unwritable, UnwritableMessage, ex);
            }

            _snapshot = new Snapshot(text, next, null);
            written?.Invoke();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private Snapshot ReadSnapshot()
    {
        string text;
        try
        {
            text = File.ReadAllText(path, StrictUtf8);
        }
        catch (FileNotFoundException)
        {
            return new Snapshot(null, [], null);
        }
        catch (DirectoryNotFoundException)
        {
            return new Snapshot(null, [], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new Snapshot(null, [], new StudioStyleCatalogException(StudioStyleCatalogError.Unreadable, UnreadableMessage, ex));
        }

        try
        {
            return new Snapshot(text, Parse(text), null);
        }
        catch (StudioStyleCatalogException ex)
        {
            return new Snapshot(text, [], ex);
        }
    }

    private static ImmutableArray<StudioSavedStyle> Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Unreadable();
            }

            if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out var versionNumber) || versionNumber < 1)
            {
                throw Unreadable();
            }

            if (versionNumber > CurrentVersion)
            {
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Unreadable, NewerMessage);
            }

            if (!root.TryGetProperty("styles", out var styles) || styles.ValueKind != JsonValueKind.Array)
            {
                throw Unreadable();
            }

            var list = ImmutableArray.CreateBuilder<StudioSavedStyle>();
            foreach (var entry in styles.EnumerateArray())
            {
                list.Add(ParseEntry(entry));
            }

            var result = list.ToImmutable();
            try
            {
                Validate(result);
            }
            catch (StudioStyleCatalogException ex) when (ex.Error != StudioStyleCatalogError.Unreadable)
            {
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Unreadable, UnreadableMessage, ex);
            }

            return result;
        }
        catch (JsonException ex)
        {
            throw new StudioStyleCatalogException(StudioStyleCatalogError.Unreadable, UnreadableMessage, ex);
        }
        catch (StudioStyleInvalidException ex)
        {
            throw new StudioStyleCatalogException(StudioStyleCatalogError.Unreadable, UnreadableMessage, ex);
        }
    }

    private static StudioSavedStyle ParseEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
            || !Guid.TryParseExact(id.GetString(), "D", out var guid) || guid == Guid.Empty
            || !entry.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
            || !entry.TryGetProperty("style", out var style) || style.ValueKind != JsonValueKind.Object)
        {
            throw Unreadable();
        }

        string? description = null;
        if (entry.TryGetProperty("description", out var descriptionElement) && descriptionElement.ValueKind != JsonValueKind.Null)
        {
            description = descriptionElement.ValueKind == JsonValueKind.String ? descriptionElement.GetString() : throw Unreadable();
        }

        return new StudioSavedStyle(guid, name.GetString()!, description, StudioStyleFile.ReadParts(style));
    }

    private static StudioStyleCatalogException Unreadable() => new(StudioStyleCatalogError.Unreadable, UnreadableMessage);

    private static void Validate(ImmutableArray<StudioSavedStyle> styles)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        foreach (var style in styles)
        {
            if (style.Id == Guid.Empty || !ids.Add(style.Id))
            {
                throw Unreadable();
            }

            if (style.Name.Trim() != style.Name)
            {
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Invalid, "The name must not start or end with a space.");
            }

            if (StudioStyleFile.NameProblem(style.Name) is { } nameProblem)
            {
                throw new StudioStyleCatalogException(StudioStyleCatalogError.Invalid, nameProblem);
            }

            if (style.Description is { } description && (description.Trim() != description || description.Length == 0 || Length(description) > StudioStyleFile.MaxDescriptionLength))
            {
                throw new StudioStyleCatalogException(
                    StudioStyleCatalogError.Invalid,
                    $"The description must be 1 to {StudioStyleFile.MaxDescriptionLength} characters.");
            }

            if (!names.Add(style.Name))
            {
                throw new StudioStyleCatalogException(
                    StudioStyleCatalogError.NameInUse,
                    $"A style named \"{style.Name}\" already exists. Choose another name.");
            }
        }
    }

    private static string Serialize(ImmutableArray<StudioSavedStyle> styles)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteStartArray("styles");
            foreach (var style in styles)
            {
                writer.WriteStartObject();
                writer.WriteString("id", style.IdText);
                writer.WriteString("name", style.Name);
                if (style.Description is not null)
                {
                    writer.WriteString("description", style.Description);
                }

                writer.WriteStartObject("style");
                StudioStyleFile.WriteParts(writer, style.Style);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
