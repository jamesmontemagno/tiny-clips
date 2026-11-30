using System.Globalization;
using System.Text;

namespace TinyClips.Core.Studio;

/// <summary>A template as listed. A local file that cannot be read is still listed, with <see cref="Error"/>, so it can be deleted.</summary>
public sealed record StudioPlanTemplateInfo(string Id, string Name, string? Description, int SegmentCount, bool IsBuiltIn, string? Error = null, bool IsHidden = false);

public sealed class StudioPlanTemplateNotFoundException(string id) : Exception($"No Studio plan template has the ID '{id}'.")
{
    public string Id { get; } = id;
}

public sealed class StudioPlanTemplateExistsException(string id) : Exception($"A Studio plan template named '{id}' already exists.")
{
    public string Id { get; } = id;
}

/// <summary>The built-in templates shipped with the app and the user's own templates (docs/studio-plan-template-format.md).</summary>
public sealed class StudioPlanTemplateStore
{
    public const string BuiltInPrefix = "builtin:";
    private const int MaxStemLength = 80;

    // The current catalog also keeps stale development outputs from reintroducing retired templates.
    private static readonly string[] BuiltInOrder = ["basic-video", "tutorial", "feature-announcement"];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly string _builtInDirectory;

    public StudioPlanTemplateStore(string builtInDirectory, string localDirectory)
    {
        _builtInDirectory = Path.GetFullPath(builtInDirectory);
        LocalDirectory = Path.GetFullPath(localDirectory);
    }

    public static string DefaultLocalDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyClips", "StudioTemplates");

    /// <summary>Where the app's build puts the shared built-in templates (shared/studio/templates).</summary>
    public static string DefaultBuiltInDirectory => Path.Combine(AppContext.BaseDirectory, "StudioTemplates");

    public string LocalDirectory { get; }

    public static bool IsBuiltIn(string id) => id.StartsWith(BuiltInPrefix, StringComparison.Ordinal);

    public IReadOnlyList<StudioPlanTemplateInfo> List()
    {
        var builtIns = Files(_builtInDirectory)
            .Where(stem => BuiltInOrder.Contains(stem, StringComparer.Ordinal))
            .Select(stem => Describe(BuiltInPrefix + stem, stem, isBuiltIn: true))
            .OrderBy(info => Array.IndexOf(BuiltInOrder, info.Id[BuiltInPrefix.Length..]) is var i and >= 0 ? i : int.MaxValue)
            .ThenBy(info => info.Name, StringComparer.CurrentCultureIgnoreCase);
        var local = Files(LocalDirectory)
            .Select(stem => Describe(stem, stem, isBuiltIn: false))
            .OrderBy(info => info.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(info => info.Id, StringComparer.Ordinal);
        return [.. builtIns, .. local];
    }

    /// <exception cref="StudioPlanTemplateNotFoundException">No template has that ID.</exception>
    /// <exception cref="StudioPlanTemplateInvalidException">The file is not a usable template.</exception>
    public StudioPlanTemplateReadResult Get(string id) => ReadFile(PathOf(id));

    /// <summary>Saves a local template under a file name made from its name, and returns its ID.</summary>
    /// <exception cref="StudioPlanTemplateExistsException">A local template has that file name and <paramref name="replace"/> is false.</exception>
    public string Save(StudioPlanTemplate template, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(template);
        var json = StudioPlanTemplateJson.Write(template);
        var id = FileStem(template.Name);
        var path = Path.Combine(LocalDirectory, id + StudioPlanTemplate.FileExtension);
        Directory.CreateDirectory(LocalDirectory);
        if (!replace && File.Exists(path))
        {
            throw new StudioPlanTemplateExistsException(id);
        }

        try
        {
            WriteFile(path, json, replace);
        }
        catch (IOException) when (!replace && File.Exists(path))
        {
            throw new StudioPlanTemplateExistsException(id);
        }

        return id;
    }

    /// <summary>Reads a template file from anywhere and saves it as a local template.</summary>
    public (string Id, IReadOnlyList<string> Warnings) Import(string path, bool replace = false)
    {
        var read = ReadFile(Path.GetFullPath(path));
        return (Save(read.Template, replace), read.Warnings);
    }

    /// <summary>Reads the text of a template file and saves it as a local template.</summary>
    /// <exception cref="StudioPlanTemplateInvalidException">The text is not a usable template.</exception>
    public (string Id, string Name, IReadOnlyList<string> Warnings) ImportText(string json, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (Encoding.UTF8.GetByteCount(json) > StudioPlanTemplate.MaxFileBytes)
        {
            throw new StudioPlanTemplateInvalidException(string.Empty, "The template is larger than 1 MB.");
        }

        var read = StudioPlanTemplateJson.Read(json.TrimStart('\uFEFF'));
        return (Save(read.Template, replace), read.Template.Name, read.Warnings);
    }

    /// <summary>Writes a template to <paramref name="destinationPath"/> in the shared file format.</summary>
    /// <exception cref="IOException">The destination exists and <paramref name="replace"/> is false.</exception>
    public void Export(string id, string destinationPath, bool replace = false)
    {
        var json = StudioPlanTemplateJson.Write(Get(id).Template);
        var destination = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        WriteFile(destination, json, replace);
    }

    /// <exception cref="InvalidOperationException">The template is built in.</exception>
    public void Delete(string id)
    {
        if (IsBuiltIn(id))
        {
            throw new InvalidOperationException("Built-in templates can't be deleted.");
        }

        var path = PathOf(id);
        File.Delete(path);
    }

    /// <summary>Changes only the local picker preference; bundled files and agent access stay intact.</summary>
    public void SetHidden(string id, bool hidden)
    {
        if (!IsBuiltIn(id))
        {
            throw new InvalidOperationException("Only built-in templates can be hidden.");
        }

        _ = PathOf(id);
        var path = HiddenMarkerPath(id);
        if (hidden)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var marker = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string HiddenMarkerPath(string id) =>
        Path.Combine(LocalDirectory, "HiddenBuiltIns", id[BuiltInPrefix.Length..] + ".hidden");

    /// <summary>The file name for a template name: letters, digits, spaces, '-' and '_', trimmed, at most 80 characters.</summary>
    public static string FileStem(string name)
    {
        var kept = new StringBuilder();
        foreach (var rune in (name ?? string.Empty).Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            if (Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber || rune.Value is ' ' or '-' or '_')
            {
                kept.Append(rune.ToString());
            }
        }

        var stem = kept.ToString().Trim();
        var runes = stem.EnumerateRunes().ToArray();
        if (runes.Length > MaxStemLength)
        {
            stem = string.Concat(runes.Take(MaxStemLength).Select(rune => rune.ToString())).TrimEnd();
        }

        if (stem.Length == 0)
        {
            return "Template";
        }

        // Windows reserves device names even with an extension.
        return ReservedNames.Contains(stem) ? stem + "_" : stem;
    }

    private StudioPlanTemplateInfo Describe(string id, string stem, bool isBuiltIn)
    {
        var hidden = isBuiltIn && File.Exists(HiddenMarkerPath(id));
        try
        {
            var template = Get(id).Template;
            return new StudioPlanTemplateInfo(id, template.Name, template.Description, template.Segments.Count, isBuiltIn, IsHidden: hidden);
        }
        catch (Exception ex) when (ex is StudioPlanTemplateInvalidException or StudioPlanTemplateNotFoundException or IOException or UnauthorizedAccessException)
        {
            return new StudioPlanTemplateInfo(id, stem, null, 0, isBuiltIn, ex.Message, hidden);
        }
    }

    private string PathOf(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var (directory, stem) = IsBuiltIn(id) ? (_builtInDirectory, id[BuiltInPrefix.Length..]) : (LocalDirectory, id);
        if (stem.Length == 0 || stem is "." or ".." || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new StudioPlanTemplateNotFoundException(id);
        }

        var path = Path.GetFullPath(Path.Combine(directory, stem + StudioPlanTemplate.FileExtension));
        if (!string.Equals(Path.GetDirectoryName(path), directory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path))
        {
            throw new StudioPlanTemplateNotFoundException(id);
        }

        return path;
    }

    private static IEnumerable<string> Files(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*" + StudioPlanTemplate.FileExtension)
            .Select(Path.GetFileName)
            .Where(name => name!.EndsWith(StudioPlanTemplate.FileExtension, StringComparison.OrdinalIgnoreCase))
            .Select(name => name![..^StudioPlanTemplate.FileExtension.Length])
            .Where(stem => stem.Length > 0)
            .ToArray();
    }

    private static StudioPlanTemplateReadResult ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The template file was not found.", path);
        }

        if (info.Length > StudioPlanTemplate.MaxFileBytes)
        {
            throw new StudioPlanTemplateInvalidException(string.Empty, "The template is larger than 1 MB.");
        }

        string json;
        try
        {
            json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(path));
        }
        catch (DecoderFallbackException)
        {
            throw new StudioPlanTemplateInvalidException(string.Empty, "The template is not UTF-8 text.");
        }

        return StudioPlanTemplateJson.Read(json.TrimStart('\uFEFF'));
    }

    private static void WriteFile(string path, string text, bool replace)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        if (!replace)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            return;
        }

        var staged = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(staged, bytes);
            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
