using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using LibraryHub.Web.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace LibraryHub.Web;

public sealed record CatalogReadSnapshot(
    IReadOnlyList<IndexedBookSearchEntry> ShelfBooks,
    IReadOnlyList<IndexedCategorySearchEntry> Categories,
    IReadOnlyList<CatalogCategoryRow> CategoryRows,
    IReadOnlyList<string> Authors,
    IReadOnlyDictionary<int, int> CountByCategory,
    int TotalActiveBooks,
    int AvailableBookTitles,
    int TotalReaders,
    SystemSettings Settings);

public sealed class CatalogReadCache(IMemoryCache cache)
{
    private const string SnapshotKey = "libraryhub:catalog:snapshot:v1";
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<CatalogReadSnapshot> GetSnapshotAsync(LibraryDbContext db, CancellationToken ct)
    {
        if (cache.TryGetValue(SnapshotKey, out CatalogReadSnapshot? cached) && cached is not null)
            return cached;

        await _gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(SnapshotKey, out cached) && cached is not null)
                return cached;

            var rawBooks = await db.Books.AsNoTracking()
                .Where(x => !x.IsDeleted && (x.Status == BookStatus.Available || x.Status == BookStatus.OutOfStock))
                .OrderBy(x => x.PublicationYear)
                .ThenBy(x => x.Id)
                .Select(x => new
                {
                    x.Id,
                    x.Title,
                    AuthorName = x.Author != null ? x.Author.Name : "Thư viện LibraryHub",
                    CategoryName = x.Category != null ? x.Category.Name : "Tổng hợp",
                    x.CategoryId,
                    x.PublicationYear,
                    x.PageCount,
                    x.Isbn,
                    x.Keywords,
                    x.Description,
                    x.AvailableQuantity,
                    x.Status,
                    x.ViewCount,
                    x.CreatedAt,
                    x.CoverImagePath
                })
                .ToListAsync(ct);

            var shelfBooks = new List<IndexedBookSearchEntry>(rawBooks.Count);
            var countByCategory = new Dictionary<int, int>();
            var authorSet = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
            var availableTitles = 0;

            foreach (var b in rawBooks)
            {
                shelfBooks.Add(SmartSearchHelper.BuildBookEntry(
                    b.Id,
                    b.Title,
                    b.AuthorName,
                    b.CategoryName,
                    b.CategoryId,
                    b.PublicationYear,
                    b.PageCount,
                    b.Isbn,
                    b.Keywords,
                    b.Description,
                    b.AvailableQuantity,
                    b.Status,
                    b.ViewCount,
                    b.CreatedAt,
                    b.CoverImagePath));

                countByCategory[b.CategoryId] = countByCategory.GetValueOrDefault(b.CategoryId) + 1;
                if (!string.IsNullOrWhiteSpace(b.AuthorName) && b.AuthorName != "Thư viện LibraryHub")
                    authorSet.Add(b.AuthorName);
                if (b.Status == BookStatus.Available && b.AvailableQuantity > 0)
                    availableTitles++;
            }

            var rawCategories = await db.Categories.AsNoTracking()
                .Where(x => !x.IsDeleted)
                .Select(x => new { x.Id, x.Name, x.Description, x.ImagePath })
                .ToListAsync(ct);

            var categories = rawCategories
                .Select(c => SmartSearchHelper.BuildCategoryEntry(
                    c.Id,
                    c.Name,
                    c.Description,
                    c.ImagePath,
                    countByCategory.GetValueOrDefault(c.Id)))
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var categoryRows = categories
                .Select(c => new CatalogCategoryRow(c.Id, c.Name, c.BookCount, c.ImagePath))
                .ToList();

            var totalReaders = await db.Readers.AsNoTracking().CountAsync(x => !x.IsDeleted, ct);
            var settings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? new SystemSettings();

            var snapshot = new CatalogReadSnapshot(
                shelfBooks,
                categories,
                categoryRows,
                [.. authorSet],
                countByCategory,
                shelfBooks.Count,
                availableTitles,
                totalReaders,
                settings);

            cache.Set(SnapshotKey, snapshot, SnapshotTtl);
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate() => cache.Remove(SnapshotKey);
}
