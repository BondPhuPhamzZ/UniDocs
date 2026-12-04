using Microsoft.AspNetCore.Builder;
using UniDocs.Services;
using Xunit;

namespace UniDocs.Tests;

public sealed class DocumentUploadFileTests
{
    [Fact]
    public void ReadsLegacyFilesAndPrefersPrivateStorage()
    {
        var root = Directory.CreateTempSubdirectory("unidocs-storage-").FullName;
        var web = Directory.CreateDirectory(Path.Combine(root, "public")).FullName;
        var legacy = Directory.CreateDirectory(Path.Combine(web, "uploads")).FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root, WebRootPath = web });
        var storage = new DocumentUploadFile(builder.Environment, builder.Configuration);
        var (key, file) = storage.Allocate(".pdf");

        var oldFile = Path.Combine(legacy, file.Name);
        File.WriteAllText(oldFile, "legacy");
        Assert.Equal(oldFile, storage.Find(key)?.FullName);

        File.WriteAllText(file.FullName, "new");
        Assert.Equal(file.FullName, storage.Find(key)?.FullName);
        Assert.False(file.FullName.StartsWith(web, StringComparison.OrdinalIgnoreCase));
        Assert.Null(storage.Find("/uploads/../outside.pdf"));
        Assert.Null(storage.Find("/uploads/nested\\file.pdf"));
        storage.Delete(key);
        Assert.Null(storage.Find(key));
        Assert.False(File.Exists(oldFile));
    }

    [Fact]
    public void RefusesAStorageRootInsideThePublicDirectory()
    {
        var root = Directory.CreateTempSubdirectory("unidocs-storage-").FullName;
        var web = Directory.CreateDirectory(Path.Combine(root, "public")).FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root, WebRootPath = web });
        builder.Configuration["DocumentStorage:Root"] = Path.Combine(web, "documents");
        Assert.Throws<InvalidOperationException>(() => new DocumentUploadFile(builder.Environment, builder.Configuration));
    }
}
