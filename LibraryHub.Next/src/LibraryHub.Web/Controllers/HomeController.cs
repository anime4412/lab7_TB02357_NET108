using System.Security.Claims;
using LibraryHub.Domain;
using LibraryHub.Application;
using LibraryHub.Infrastructure;
using LibraryHub.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LibraryHub.Web.Controllers;

public sealed class HomeController(
    LibraryDbContext db,
    IPermissionService permissions,
    CatalogReadCache catalogCache,
    IConfiguration configuration) : Controller
{
    public async Task<IActionResult> Index(string? q, int page = 1)
    {
        const int pageSize = 8;
        page = Math.Max(1, page);
        var ct = HttpContext.RequestAborted;
        var snapshot = await catalogCache.GetSnapshotAsync(db, ct);

        var query = db.Books.AsNoTracking().Include(x => x.Author).Include(x => x.Category)
            .Where(x => !x.IsDeleted
                && (x.Status == BookStatus.Available || x.Status == BookStatus.OutOfStock));

        List<Book> books;
        int totalMatchedBooks;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var (normQuery, queryTokens) = SmartSearchHelper.PrepareQuery(q);
            var ranked = snapshot.ShelfBooks
                .Select(b => (b.Id, b.ViewCount, Score: SmartSearchHelper.ScoreIndexedBook(b, normQuery, queryTokens)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.ViewCount)
                .ToList();

            totalMatchedBooks = ranked.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalMatchedBooks / (double)pageSize));
            if (page > totalPages) page = totalPages;
            var pageSlice = ranked.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            var topIds = pageSlice.Select(x => x.Id).ToList();
            if (topIds.Count == 0)
            {
                books = [];
            }
            else
            {
                var orderMap = new Dictionary<int, int>(pageSlice.Count);
                for (var i = 0; i < pageSlice.Count; i++) orderMap[pageSlice[i].Id] = i;
                books = (await query.Where(x => topIds.Contains(x.Id)).ToListAsync(ct))
                    .OrderBy(x => orderMap[x.Id])
                    .ToList();
            }
        }
        else
        {
            totalMatchedBooks = snapshot.TotalActiveBooks;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalMatchedBooks / (double)pageSize));
            if (page > totalPages) page = totalPages;
            var pageIds = snapshot.ShelfBooks
                .OrderByDescending(x => x.ViewCount)
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(x => x.Id)
                .ToList();

            if (pageIds.Count == 0)
            {
                books = [];
            }
            else
            {
                var orderMap = new Dictionary<int, int>(pageIds.Count);
                for (var i = 0; i < pageIds.Count; i++) orderMap[pageIds[i]] = i;
                books = (await query.Where(x => pageIds.Contains(x.Id)).ToListAsync(ct))
                    .OrderBy(x => orderMap[x.Id])
                    .ToList();
            }
        }

        var newBookIds = snapshot.ShelfBooks
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Take(4)
            .Select(x => x.Id)
            .ToList();
        var loadedById = books.ToDictionary(x => x.Id);
        var missingNewIds = newBookIds.Where(id => !loadedById.ContainsKey(id)).ToList();
        if (missingNewIds.Count > 0)
        {
            var extraNewBooks = await query.Where(x => missingNewIds.Contains(x.Id)).ToListAsync(ct);
            foreach (var b in extraNewBooks) loadedById[b.Id] = b;
        }
        var newBooks = newBookIds
            .Where(loadedById.ContainsKey)
            .Select(id => loadedById[id])
            .ToList();

        var ids = loadedById.Keys.ToList();
        var ratings = ids.Count == 0
            ? new Dictionary<int, decimal>()
            : await db.BookRatings.AsNoTracking()
                .Where(x => ids.Contains(x.BookId))
                .GroupBy(x => x.BookId)
                .ToDictionaryAsync(x => x.Key, x => x.Average(y => (decimal)y.Stars), ct);

        return View(new CatalogPage(
            q,
            books,
            newBooks,
            snapshot.CategoryRows.Take(12).ToList(),
            snapshot.TotalActiveBooks,
            snapshot.TotalReaders,
            snapshot.Settings.BorrowPeriodDays,
            ratings,
            page,
            pageSize,
            totalMatchedBooks,
            snapshot.ShelfBooks));
    }

    [HttpGet("/catalog")]
    [HttpGet("/books")]
    public async Task<IActionResult> Catalog(
        string? q,
        int? categoryId,
        string? author,
        string? sort = "popular",
        bool availableOnly = false,
        int page = 1)
    {
        const int pageSize = 12;
        page = Math.Max(1, page);
        sort = string.IsNullOrWhiteSpace(sort) ? "popular" : sort.Trim().ToLowerInvariant();
        var ct = HttpContext.RequestAborted;
        var snapshot = await catalogCache.GetSnapshotAsync(db, ct);

        IEnumerable<IndexedBookSearchEntry> filtered = snapshot.ShelfBooks;
        if (categoryId is > 0)
            filtered = filtered.Where(x => x.CategoryId == categoryId.Value);
        if (!string.IsNullOrWhiteSpace(author))
        {
            var trimmedAuthor = author.Trim();
            filtered = filtered.Where(x => string.Equals(x.AuthorName, trimmedAuthor, StringComparison.OrdinalIgnoreCase));
        }
        if (availableOnly)
            filtered = filtered.Where(x => x.Status == BookStatus.Available && x.AvailableQuantity > 0);

        List<int> pageIds;
        int totalMatchedBooks;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var (normQuery, queryTokens) = SmartSearchHelper.PrepareQuery(q);
            var scored = filtered
                .Select(b => (Book: b, Score: SmartSearchHelper.ScoreIndexedBook(b, normQuery, queryTokens)))
                .Where(x => x.Score > 0);

            var ordered = sort switch
            {
                "newest" => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Book.CreatedAt),
                "year_desc" => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Book.PublicationYear),
                "year_asc" => scored.OrderByDescending(x => x.Score).ThenBy(x => x.Book.PublicationYear),
                "title_asc" => scored.OrderByDescending(x => x.Score).ThenBy(x => x.Book.Title, StringComparer.CurrentCultureIgnoreCase),
                _ => scored.OrderByDescending(x => x.Score).ThenByDescending(x => x.Book.ViewCount)
            };

            var rankedIds = ordered.Select(x => x.Book.Id).ToList();
            totalMatchedBooks = rankedIds.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalMatchedBooks / (double)pageSize));
            if (page > totalPages) page = totalPages;
            pageIds = rankedIds.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }
        else
        {
            var ordered = sort switch
            {
                "newest" => filtered.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id),
                "year_desc" => filtered.OrderByDescending(x => x.PublicationYear).ThenBy(x => x.Id),
                "year_asc" => filtered.OrderBy(x => x.PublicationYear).ThenBy(x => x.Id),
                "title_asc" => filtered.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id),
                _ => filtered.OrderByDescending(x => x.ViewCount).ThenBy(x => x.Id)
            };

            var allIds = ordered.Select(x => x.Id).ToList();
            totalMatchedBooks = allIds.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalMatchedBooks / (double)pageSize));
            if (page > totalPages) page = totalPages;
            pageIds = allIds.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }

        List<Book> books;
        if (pageIds.Count == 0)
        {
            books = [];
        }
        else
        {
            var orderMap = new Dictionary<int, int>(pageIds.Count);
            for (var i = 0; i < pageIds.Count; i++) orderMap[pageIds[i]] = i;
            books = (await db.Books.AsNoTracking()
                    .Include(x => x.Author)
                    .Include(x => x.Category)
                    .Where(x => pageIds.Contains(x.Id))
                    .ToListAsync(ct))
                .OrderBy(x => orderMap[x.Id])
                .ToList();
        }

        var ratings = pageIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await db.BookRatings.AsNoTracking()
                .Where(x => pageIds.Contains(x.BookId))
                .GroupBy(x => x.BookId)
                .ToDictionaryAsync(x => x.Key, x => x.Average(y => (decimal)y.Stars), ct);

        return View(new DedicatedCatalogPage(
            q,
            categoryId,
            author,
            sort,
            availableOnly,
            books,
            snapshot.CategoryRows,
            snapshot.Authors,
            snapshot.TotalActiveBooks,
            snapshot.AvailableBookTitles,
            totalMatchedBooks,
            snapshot.Settings.BorrowPeriodDays,
            ratings,
            page,
            pageSize));
    }

    [HttpGet("/books/{id:int}")]
    public async Task<IActionResult> Book(int id)
    {
        var ct = HttpContext.RequestAborted;
        var updated = await db.Books.Where(x => x.Id == id && !x.IsDeleted)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ViewCount, y => y.ViewCount + 1), ct);
        if (updated == 0) return NotFound();

        var book = await db.Books.AsNoTracking()
            .Include(x => x.Author).Include(x => x.Category)
            .Include(x => x.Publisher).Include(x => x.Shelf)
            .SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (book is null) return NotFound();

        var ratingStats = await db.BookRatings.AsNoTracking()
            .Where(x => x.BookId == id)
            .GroupBy(_ => 1)
            .Select(g => new { Avg = g.Average(y => (decimal)y.Stars), Count = g.Count() })
            .SingleOrDefaultAsync(ct);

        var comments = await (
            from comment in db.BookComments.AsNoTracking()
            join reader in db.Readers.AsNoTracking() on comment.ReaderId equals reader.Id
            where comment.BookId == id && !comment.IsDeleted
            orderby comment.CreatedAt descending
            select new BookCommentRow(
                comment,
                reader,
                db.BookCommentLikes.Count(x => x.BookCommentId == comment.Id)))
            .Take(30).ToListAsync(ct);

        var readerId = User.Identity?.IsAuthenticated == true
            && Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            ? await db.Readers.AsNoTracking().Where(x => x.UserAccountId == accountId && !x.IsDeleted)
                .Select(x => (int?)x.Id).SingleOrDefaultAsync(ct)
            : null;

        return View(new BookPageViewModel(
            book,
            ratingStats?.Avg ?? 0,
            ratingStats?.Count ?? 0,
            comments,
            readerId.HasValue && await db.BookFavorites.AsNoTracking().AnyAsync(x => x.BookId == id && x.ReaderId == readerId.Value, ct),
            readerId.HasValue
                ? await db.BookRatings.AsNoTracking().Where(x => x.BookId == id && x.ReaderId == readerId.Value)
                    .Select(x => (int?)x.Stars).SingleOrDefaultAsync(ct)
                : null,
            readerId.HasValue
                ? await db.ReadingHistories.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.BookId == id && x.ReaderId == readerId.Value, ct)
                : null));
    }

    private static readonly HashSet<string> ValidReaderSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "overview", "cart", "borrows", "reservations", "fines",
        "history", "favorites", "notifications", "profile"
    };

    [Authorize]
    [HttpGet("/me/{section?}")]
    public async Task<IActionResult> ReaderSpace(string section = "overview")
    {
        var ct = HttpContext.RequestAborted;
        section = section.Trim().ToLowerInvariant();
        if (!ValidReaderSections.Contains(section)) return NotFound();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId))
            return Challenge();

        var reader = await db.Readers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserAccountId == accountId && !x.IsDeleted, ct);
        if (reader is null) return Forbid();

        var isOverview = section == "overview";
        var borrows = await db.BorrowSlips.AsNoTracking()
            .Include(x => x.Details).ThenInclude(x => x.Book)
            .AsSplitQuery()
            .Where(x => x.ReaderId == reader.Id)
            .OrderByDescending(x => x.RequestedAt).Take(50).ToListAsync(ct);

        var fines = await db.Fines.AsNoTracking().Include(x => x.Details)
            .Where(x => x.ReaderId == reader.Id)
            .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);

        IReadOnlyList<ReaderReservationRow> reservations = (isOverview || section == "reservations")
            ? await (
                from reservation in db.Reservations.AsNoTracking()
                join book in db.Books.AsNoTracking() on reservation.BookId equals book.Id
                where reservation.ReaderId == reader.Id
                orderby reservation.ReservedAt descending
                select new ReaderReservationRow(reservation, book))
                .Take(50).ToListAsync(ct)
            : [];

        IReadOnlyList<ReaderHistoryRow> reading = (isOverview || section == "history")
            ? await (
                from history in db.ReadingHistories.AsNoTracking()
                join book in db.Books.AsNoTracking() on history.BookId equals book.Id
                where history.ReaderId == reader.Id
                orderby history.LastReadAt descending
                select new ReaderHistoryRow(history, book))
                .Take(30).ToListAsync(ct)
            : [];

        IReadOnlyList<Notification> notifications;
        int unreadNotifications;
        if (isOverview || section == "notifications")
        {
            notifications = await db.Notifications.AsNoTracking()
                .Where(x => x.RecipientAccountId == accountId)
                .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);
            unreadNotifications = notifications.Count(x => !x.IsRead);
        }
        else
        {
            notifications = [];
            unreadNotifications = await db.Notifications.AsNoTracking()
                .CountAsync(x => x.RecipientAccountId == accountId && !x.IsRead, ct);
        }

        IReadOnlyList<Book> favorites = (isOverview || section == "favorites")
            ? await (
                from favorite in db.BookFavorites.AsNoTracking()
                join book in db.Books.AsNoTracking() on favorite.BookId equals book.Id
                where favorite.ReaderId == reader.Id && !book.IsDeleted
                orderby favorite.CreatedAt descending
                select book).Take(30).ToListAsync(ct)
            : [];

        var featuredBookIds = section == "profile"
            ? await db.ReaderFeaturedBooks.AsNoTracking()
                .Where(x => x.ReaderId == reader.Id)
                .OrderBy(x => x.DisplayOrder)
                .Select(x => x.BookId)
                .ToListAsync(ct)
            : null;
        var showcaseBooks = section == "profile"
            ? await db.Books.AsNoTracking()
                .Where(x => !x.IsDeleted && (x.Status == BookStatus.Available || x.Status == BookStatus.OutOfStock))
                .OrderBy(x => x.Title)
                .Take(100)
                .ToListAsync(ct)
            : null;

        var vietQr = section == "fines"
            ? configuration.GetSection(VietQrOptions.Section).Get<VietQrOptions>() ?? new VietQrOptions()
            : null;

        return View(new ReaderSpaceViewModel(
            reader, borrows, reservations, fines, reading, notifications, favorites,
            unreadNotifications, section, featuredBookIds, showcaseBooks, vietQr));
    }

    [HttpGet("/readers/{id:int}")]
    public async Task<IActionResult> ReaderProfile(int id)
    {
        var ct = HttpContext.RequestAborted;
        var reader = await db.Readers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (reader is null) return NotFound();
        var featuredIds = await db.ReaderFeaturedBooks.AsNoTracking()
            .Where(x => x.ReaderId == id)
            .OrderBy(x => x.DisplayOrder)
            .Select(x => x.BookId)
            .ToListAsync(ct);
        var featuredMap = featuredIds.Count > 0
            ? await db.Books.AsNoTracking().Include(x => x.Author)
                .Where(x => featuredIds.Contains(x.Id) && !x.IsDeleted)
                .ToDictionaryAsync(x => x.Id, ct)
            : new Dictionary<int, Book>();
        var featuredBooks = featuredIds.Where(featuredMap.ContainsKey).Select(i => featuredMap[i]).ToList();
        var comments = await (
            from comment in db.ProfileComments.AsNoTracking()
            join author in db.Readers.AsNoTracking() on comment.AuthorId equals author.Id
            where comment.ProfileOwnerId == id && !comment.IsDeleted && !author.IsDeleted
            orderby comment.CreatedAt descending
            select new ProfileCommentRow(comment, author))
            .Take(40)
            .ToListAsync(ct);
        var canPost = User.Identity?.IsAuthenticated == true
            && !User.IsInRole("Staff")
            && !User.IsInRole("Administrator");
        return View(new ReaderPublicProfileViewModel(reader, featuredBooks, comments, canPost));
    }

    [Authorize]
    [HttpGet("/me/{section}/{id:int}")]
    public IActionResult ReaderSpaceItem(string section, int id)
    {
        section = section.Trim().ToLowerInvariant();
        var target = section switch
        {
            "borrows" => $"/me/borrows#borrow-{id}",
            "reservations" => $"/me/reservations#reservation-{id}",
            "fines" => $"/me/fines#fine-{id}",
            "notifications" => $"/me/notifications#notification-{id}",
            _ => null
        };
        return target is null ? NotFound() : LocalRedirect(target);
    }

    [Authorize(Policy = "InternalOnly")]
    [HttpGet("/admin")]
    public async Task<IActionResult> Admin(DateOnly? from, DateOnly? to)
    {
        var ct = HttpContext.RequestAborted;
        if (!User.IsInRole("Administrator")
            && (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
                || !await permissions.HasAsync(accountId, PermissionCodes.ReportView, ct)))
            return Forbid();

        var localNow = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(localNow.Date);
        var toDate = to ?? today;
        var fromDate = from ?? toDate.AddDays(-29);
        if (fromDate > toDate) (fromDate, toDate) = (toDate, fromDate);
        if (toDate.DayNumber - fromDate.DayNumber > 365) fromDate = toDate.AddDays(-365);

        var offset = localNow.Offset;
        var startUtc = new DateTimeOffset(fromDate.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var endExclusiveUtc = new DateTimeOffset(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();

        var borrowCounts = await db.BorrowSlips.AsNoTracking()
            .GroupBy(x => x.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var borrowingTotal = borrowCounts.GetValueOrDefault(BorrowStatus.Borrowing)
            + borrowCounts.GetValueOrDefault(BorrowStatus.Overdue)
            + borrowCounts.GetValueOrDefault(BorrowStatus.PendingExtension);

        BorrowStatus[] realizedStatuses =
        [
            BorrowStatus.Borrowing,
            BorrowStatus.Overdue,
            BorrowStatus.PendingExtension,
            BorrowStatus.Returned,
            BorrowStatus.Completed,
            BorrowStatus.LostOrDamaged
        ];

        var periodSlips = await db.BorrowSlips.AsNoTracking()
            .Where(x => (x.RequestedAt >= startUtc && x.RequestedAt < endExclusiveUtc)
                || (x.ReturnedAt != null && x.ReturnedAt >= startUtc && x.ReturnedAt < endExclusiveUtc))
            .Select(x => new { x.RequestedAt, x.ReturnedAt, x.Status })
            .ToListAsync(ct);

        var periodBorrows = periodSlips.Count(x =>
            x.RequestedAt >= startUtc && x.RequestedAt < endExclusiveUtc
            && x.Status != BorrowStatus.Cancelled
            && x.Status != BorrowStatus.CanceledDueToTimeout);
        var periodReturns = periodSlips.Count(x =>
            x.ReturnedAt.HasValue && x.ReturnedAt.Value >= startUtc && x.ReturnedAt.Value < endExclusiveUtc);

        var periodFines = await db.Fines.AsNoTracking()
            .Where(x => (x.CreatedAt >= startUtc && x.CreatedAt < endExclusiveUtc)
                || (x.PaidAt != null && x.PaidAt >= startUtc && x.PaidAt < endExclusiveUtc))
            .Select(x => new { x.Type, x.Amount, x.PaidAmount, x.Status, x.CreatedAt, x.PaidAt })
            .ToListAsync(ct);

        var periodFineCollected = periodFines
            .Where(x => x.PaidAmount > 0 && ((x.PaidAt ?? x.CreatedAt) >= startUtc && (x.PaidAt ?? x.CreatedAt) < endExclusiveUtc))
            .Sum(x => x.PaidAmount);

        var periodNewReaders = await db.Readers.AsNoTracking()
            .CountAsync(x => !x.IsDeleted && x.CreatedAt >= startUtc && x.CreatedAt < endExclusiveUtc, ct);

        var spanDays = toDate.DayNumber - fromDate.DayNumber + 1;
        var trend = new List<AnalyticsTrendPoint>();
        if (spanDays <= 31)
        {
            var borrowByDay = periodSlips
                .Where(x => x.RequestedAt >= startUtc && x.RequestedAt < endExclusiveUtc
                    && x.Status != BorrowStatus.Cancelled && x.Status != BorrowStatus.CanceledDueToTimeout)
                .GroupBy(x => DateOnly.FromDateTime(x.RequestedAt.ToOffset(offset).Date))
                .ToDictionary(g => g.Key, g => g.Count());
            var returnByDay = periodSlips
                .Where(x => x.ReturnedAt.HasValue && x.ReturnedAt.Value >= startUtc && x.ReturnedAt.Value < endExclusiveUtc)
                .GroupBy(x => DateOnly.FromDateTime(x.ReturnedAt!.Value.ToOffset(offset).Date))
                .ToDictionary(g => g.Key, g => g.Count());
            for (var d = fromDate; d <= toDate; d = d.AddDays(1))
            {
                trend.Add(new AnalyticsTrendPoint(
                    d.ToString("dd/MM"),
                    borrowByDay.GetValueOrDefault(d),
                    returnByDay.GetValueOrDefault(d)));
            }
        }
        else if (spanDays <= 120)
        {
            for (var cursor = fromDate; cursor <= toDate; cursor = cursor.AddDays(7))
            {
                var bucketEnd = cursor.AddDays(6) > toDate ? toDate : cursor.AddDays(6);
                var bCount = periodSlips.Count(x =>
                {
                    if (x.Status is BorrowStatus.Cancelled or BorrowStatus.CanceledDueToTimeout) return false;
                    var ld = DateOnly.FromDateTime(x.RequestedAt.ToOffset(offset).Date);
                    return ld >= cursor && ld <= bucketEnd;
                });
                var rCount = periodSlips.Count(x =>
                {
                    if (!x.ReturnedAt.HasValue) return false;
                    var ld = DateOnly.FromDateTime(x.ReturnedAt.Value.ToOffset(offset).Date);
                    return ld >= cursor && ld <= bucketEnd;
                });
                trend.Add(new AnalyticsTrendPoint($"{cursor:dd/MM}", bCount, rCount));
            }
        }
        else
        {
            var cursor = new DateOnly(fromDate.Year, fromDate.Month, 1);
            var endMonth = new DateOnly(toDate.Year, toDate.Month, 1);
            while (cursor <= endMonth)
            {
                var nextMonth = cursor.AddMonths(1);
                var bCount = periodSlips.Count(x =>
                {
                    if (x.Status is BorrowStatus.Cancelled or BorrowStatus.CanceledDueToTimeout) return false;
                    var ld = DateOnly.FromDateTime(x.RequestedAt.ToOffset(offset).Date);
                    return ld >= cursor && ld < nextMonth;
                });
                var rCount = periodSlips.Count(x =>
                {
                    if (!x.ReturnedAt.HasValue) return false;
                    var ld = DateOnly.FromDateTime(x.ReturnedAt.Value.ToOffset(offset).Date);
                    return ld >= cursor && ld < nextMonth;
                });
                trend.Add(new AnalyticsTrendPoint($"T{cursor.Month}/{cursor.Year % 100:00}", bCount, rCount));
                cursor = nextMonth;
            }
        }

        var categoryShares = await (
            from detail in db.BorrowDetails.AsNoTracking()
            join slip in db.BorrowSlips.AsNoTracking() on detail.BorrowSlipId equals slip.Id
            join book in db.Books.AsNoTracking() on detail.BookId equals book.Id
            join category in db.Categories.AsNoTracking() on book.CategoryId equals category.Id
            where realizedStatuses.Contains(slip.Status)
                && slip.RequestedAt >= startUtc && slip.RequestedAt < endExclusiveUtc
            group detail by category.Name into g
            orderby g.Sum(x => x.Quantity) descending
            select new CategoryShareRow(g.Key, g.Sum(x => x.Quantity)))
            .Take(6)
            .ToListAsync(ct);

        if (categoryShares.Count == 0)
        {
            categoryShares = await (
                from detail in db.BorrowDetails.AsNoTracking()
                join slip in db.BorrowSlips.AsNoTracking() on detail.BorrowSlipId equals slip.Id
                join book in db.Books.AsNoTracking() on detail.BookId equals book.Id
                join category in db.Categories.AsNoTracking() on book.CategoryId equals category.Id
                where realizedStatuses.Contains(slip.Status)
                group detail by category.Name into g
                orderby g.Sum(x => x.Quantity) descending
                select new CategoryShareRow(g.Key, g.Sum(x => x.Quantity)))
                .Take(6)
                .ToListAsync(ct);
        }

        var allFinesForBreakdown = periodFines.Count > 0
            ? periodFines
            : await db.Fines.AsNoTracking()
                .Select(x => new { x.Type, x.Amount, x.PaidAmount, x.Status, x.CreatedAt, x.PaidAt })
                .ToListAsync(ct);

        var fineBreakdown = allFinesForBreakdown
            .Where(x => x.Status != FineStatus.Cancelled)
            .GroupBy(x => x.Type)
            .Select(g => new FineBreakdownRow(
                g.Key.ToVietnamese(),
                g.Sum(x => x.Amount),
                g.Sum(x => x.PaidAmount),
                g.Count()))
            .OrderByDescending(x => x.TotalAmount)
            .ToList();

        var bookStatusCounts = await db.Books.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .GroupBy(x => x.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var inventoryHealth = new InventoryHealthSummary(
            bookStatusCounts.GetValueOrDefault(BookStatus.Available),
            bookStatusCounts.GetValueOrDefault(BookStatus.OutOfStock),
            bookStatusCounts.GetValueOrDefault(BookStatus.Maintenance),
            bookStatusCounts.GetValueOrDefault(BookStatus.Discontinued)
                + bookStatusCounts.GetValueOrDefault(BookStatus.Hidden)
                + bookStatusCounts.GetValueOrDefault(BookStatus.Lost));

        var vm = new AdminDashboard(
            await db.Books.AsNoTracking().CountAsync(x => !x.IsDeleted, ct),
            await db.Readers.AsNoTracking().CountAsync(x => !x.IsDeleted, ct),
            borrowingTotal,
            await db.Fines.AsNoTracking()
                .Where(x => x.Status != FineStatus.Paid
                    && x.Status != FineStatus.Waived
                    && x.Status != FineStatus.Cancelled)
                .SumAsync(x => (decimal?)(x.Amount - x.PaidAmount), ct) ?? 0,
            borrowCounts.GetValueOrDefault(BorrowStatus.PendingApproval),
            borrowCounts.GetValueOrDefault(BorrowStatus.PendingExtension),
            await db.SupportTickets.AsNoTracking().CountAsync(x => x.Status != SupportTicketStatus.Closed, ct),
            await db.Reservations.AsNoTracking().CountAsync(x => x.Status == ReservationStatus.Waiting
                || x.Status == ReservationStatus.Approved || x.Status == ReservationStatus.ReadyToBorrow, ct),
            await db.BorrowSlips.AsNoTracking().Include(x => x.Reader)
                .Where(x => x.Status == BorrowStatus.PendingApproval
                    || x.Status == BorrowStatus.ApprovedAwaitingPickup
                    || x.Status == BorrowStatus.Borrowing
                    || x.Status == BorrowStatus.Overdue
                    || x.Status == BorrowStatus.PendingExtension)
                .OrderByDescending(x => x.RequestedAt).Take(8).ToListAsync(ct),
            await (from detail in db.BorrowDetails.AsNoTracking()
                join slip in db.BorrowSlips.AsNoTracking() on detail.BorrowSlipId equals slip.Id
                join book in db.Books.AsNoTracking() on detail.BookId equals book.Id
                where realizedStatuses.Contains(slip.Status)
                group detail by new { book.Id, book.Title } into grouped
                orderby grouped.Sum(x => x.Quantity) descending
                select new BookPopularityRow(grouped.Key.Id, grouped.Key.Title, grouped.Sum(x => x.Quantity)))
                .Take(5).ToListAsync(ct),
            await (from slip in db.BorrowSlips.AsNoTracking()
                join reader in db.Readers.AsNoTracking() on slip.ReaderId equals reader.Id
                where realizedStatuses.Contains(slip.Status)
                group slip by new { reader.Id, reader.FullName } into grouped
                orderby grouped.Count() descending
                select new ReaderActivityRow(grouped.Key.Id, grouped.Key.FullName, grouped.Count()))
                .Take(5).ToListAsync(ct),
            fromDate,
            toDate,
            periodBorrows,
            periodReturns,
            periodFineCollected,
            periodNewReaders,
            trend,
            categoryShares,
            fineBreakdown,
            inventoryHealth);
        return View(vm);
    }
}
