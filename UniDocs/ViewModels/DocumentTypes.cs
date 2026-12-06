namespace UniDocs.ViewModels;

/// <summary>Document types as stored in the database, with the label shown to readers.</summary>
public static class DocumentTypes
{
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["Đề thi / Kiểm tra"] = "Exam / Test",
        ["Bài giảng / Slide"] = "Lecture / Slide",
        ["Bài tập lớn"] = "Assignment / Project",
        ["Khác"] = "Other"
    };

    public static string Label(string value) => Labels.GetValueOrDefault(value, value);
}
