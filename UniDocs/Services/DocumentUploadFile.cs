namespace UniDocs.Services;

internal static class DocumentUploadFile
{
    public static FileInfo? Find(string webRoot, string storedPath)
    {
        const string prefix = "/uploads/";
        if (!storedPath.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var name = storedPath[prefix.Length..];
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':')) return null;

        var file = new FileInfo(Path.Combine(webRoot, "uploads", name));
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) ? file : null;
    }
}
