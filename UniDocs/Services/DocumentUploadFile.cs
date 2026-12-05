namespace UniDocs.Services;

public sealed class DocumentUploadFile
{
    private const string prefix = "/uploads/";
    private readonly string legacyRoot;
    private readonly string privateRoot;

    public DocumentUploadFile(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var webRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.WebRootPath));
        legacyRoot = Path.Combine(webRoot, "uploads");
        privateRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            configuration["DocumentStorage:Root"] ?? Path.Combine("App_Data", "documents"),
            environment.ContentRootPath));
        var relativeToWeb = Path.GetRelativePath(webRoot, privateRoot);
        if (relativeToWeb == "." || (!Path.IsPathRooted(relativeToWeb) && relativeToWeb != ".." &&
            !relativeToWeb.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new InvalidOperationException("DocumentStorage:Root must be outside the public web directory.");
    }

    public FileInfo? Find(string storedPath)
    {
        if (!storedPath.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var name = storedPath[prefix.Length..];
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':') ||
            name.EndsWith('.') || name.EndsWith(' ')) return null;

        return FindIn(privateRoot, name) ?? FindIn(legacyRoot, name);
    }

    public (string StoredPath, FileInfo File) Allocate(string extension)
    {
        var directory = Directory.CreateDirectory(privateRoot);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The document storage directory must not be a link.");
        var name = $"{Guid.NewGuid():N}{extension}";
        return (prefix + name, new FileInfo(Path.Combine(privateRoot, name)));
    }

    public void CheckWritable()
    {
        var (_, file) = Allocate(".probe");
        using var probe = new FileStream(file.FullName, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
            FileOptions.DeleteOnClose);
    }

    public void Delete(string storedPath)
    {
        // A legacy copy may still exist during migration.
        while (Find(storedPath) is { } file)
            file.Delete();
    }

    private static FileInfo? FindIn(string root, string name)
    {
        var directory = new DirectoryInfo(root);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var file = new FileInfo(Path.Combine(root, name));
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) ? file : null;
    }
}
