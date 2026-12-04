namespace UniDocs.ViewModels;

public sealed record PaginationViewModel(int CurrentPage, int TotalPages, string Action,
    object RouteValues, string PageParameter = "page", bool IsRazorPage = false);
