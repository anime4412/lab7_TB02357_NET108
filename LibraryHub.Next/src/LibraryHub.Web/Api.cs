using System.Security.Claims;
using LibraryHub.Application;
using LibraryHub.Domain;
using LibraryHub.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LibraryHub.Web;

public static class Api
{
    public static IEndpointRouteBuilder MapLibraryApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/v1");
        api.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            if (HttpMethods.IsGet(request.Method)
                || HttpMethods.IsHead(request.Method)
                || HttpMethods.IsOptions(request.Method))
                return await next(context);
            if (!string.Equals(
                    request.Headers["X-LibraryHub-Request"].ToString(),
                    "XMLHttpRequest",
                    StringComparison.Ordinal))
                return Results.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Yêu cầu không hợp lệ",
                    detail: "Không thể xác minh nguồn gửi yêu cầu.");
            var response = await next(context);
            context.HttpContext.RequestServices.GetService<CatalogReadCache>()?.Invalidate();
            return response;
        });
        MapCatalog(api);
        MapCirculation(api);
        MapCommunity(api);
        MapSupport(api);
        MapAdministration(api);
        return endpoints;
    }

    private static void MapCatalog(RouteGroupBuilder api)
    {
        MapSimpleCrud(api, "/categories", db => db.Categories,
            (old, value) =>
            {
                old.Name = value.Name;
                old.Description = value.Description;
                old.ImagePath = NormalizeOptional(value.ImagePath);
            },
            (db, id, ct) => db.Books.AnyAsync(b => !b.IsDeleted && b.CategoryId == id, ct));
        MapSimpleCrud(api, "/authors", db => db.Authors,
            (old, value) => { old.Name = value.Name; old.DateOfBirth = value.DateOfBirth; old.Nationality = value.Nationality; old.Biography = value.Biography; },
            (db, id, ct) => db.Books.AnyAsync(b => !b.IsDeleted && b.AuthorId == id, ct));
        MapSimpleCrud(api, "/publishers", db => db.Publishers,
            (old, value) => { old.Name = value.Name; old.Address = value.Address; old.Phone = value.Phone; old.Email = value.Email; old.Website = value.Website; },
            (db, id, ct) => db.Books.AnyAsync(b => !b.IsDeleted && b.PublisherId == id, ct));
        MapSimpleCrud(api, "/shelves", db => db.Shelves,
            (old, value) => { old.Code = value.Code; old.LocationCode = value.LocationCode; old.Name = value.Name; old.Area = value.Area; old.Description = value.Description; old.Capacity = value.Capacity; },
            (db, id, ct) => db.Books.AnyAsync(b => !b.IsDeleted && b.ShelfId == id, ct));
        MapSimpleCrud(api, "/positions", db => db.Positions,
            (old, value) => { old.Code = value.Code; old.Name = value.Name; old.Description = value.Description; old.SalaryAmount = value.SalaryAmount; old.AllowSalaryOverride = value.AllowSalaryOverride; },
            (db, id, ct) => db.Employees.AnyAsync(e => !e.IsDeleted && e.PositionId == id, ct));
        MapSimpleCrud(api, "/employee-status-options", db => db.EmployeeStatusOptions,
            (old, value) => { old.Code = value.Code; old.Name = value.Name; old.Description = value.Description; old.DisplayOrder = value.DisplayOrder; old.Status = value.Status; },
            (db, id, ct) => db.Employees.AnyAsync(e => !e.IsDeleted && e.StatusOptionId == id, ct));

        var books = api.MapGroup("/books");
        books.MapGet("/", async (LibraryDbContext db, string? q, int page = 1, int pageSize = 24) =>
        {
            page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 100);
            var query = db.Books.AsNoTracking().Include(x => x.Author).Include(x => x.Category)
                .Where(x => !x.IsDeleted
                    && (x.Status == BookStatus.Available || x.Status == BookStatus.OutOfStock));
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Title.Contains(q) || x.Isbn.Contains(q));
            var total = await query.CountAsync();
            var items = await query.OrderBy(x => x.Title).Skip((page - 1) * pageSize).Take(pageSize)
                .Select(x => new { x.Id, x.Isbn, x.Title, Author = x.Author!.Name, Category = x.Category!.Name,
                    x.CoverImagePath, x.AvailableQuantity, x.Status, x.ViewCount }).ToListAsync();
            return Results.Ok(new { items, page, pageSize, total });
        });
        books.MapGet("/{id:int}", async (int id, LibraryDbContext db) =>
        {
            var book = await db.Books.AsNoTracking().Include(x => x.Author).Include(x => x.Category)
                .Include(x => x.Publisher).Include(x => x.Shelf)
                .SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
            if (book is null) return Results.NotFound();
            if (book.Status is not (BookStatus.Available or BookStatus.OutOfStock))
                book.AvailableQuantity = 0;
            return Results.Ok(book);
        });

        api.MapGet("/search/smart", async (LibraryDbContext db, CatalogReadCache catalogCache, string? q, CancellationToken ct) =>
        {
            var raw = q?.Trim() ?? "";
            var snapshot = await catalogCache.GetSnapshotAsync(db, ct);

            if (string.IsNullOrWhiteSpace(raw))
            {
                var topBooks = snapshot.ShelfBooks
                    .OrderByDescending(x => x.ViewCount)
                    .Take(6)
                    .Select(x => new
                    {
                        id = x.Id,
                        title = x.Title,
                        author = x.AuthorName,
                        category = x.CategoryName,
                        year = x.PublicationYear,
                        coverImagePath = x.CoverImagePath,
                        availableQuantity = x.AvailableQuantity
                    })
                    .ToList();

                var topCategories = snapshot.Categories.Take(5).ToList();

                return Results.Ok(new
                {
                    query = raw,
                    books = topBooks,
                    categories = topCategories.Select(c => new
                    {
                        id = c.Id,
                        name = c.Name,
                        bookCount = c.BookCount
                    }),
                    suggestions = topCategories.Take(4).Select(c => c.Name).ToList()
                });
            }

            var (normQuery, queryTokens) = SmartSearchHelper.PrepareQuery(raw);
            var matchedBooks = snapshot.ShelfBooks
                .Select(b => (Item: b, Score: SmartSearchHelper.ScoreIndexedBook(b, normQuery, queryTokens)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Item.ViewCount)
                .Take(8)
                .Select(x => x.Item)
                .ToList();

            var matchedCategories = snapshot.Categories
                .Select(c => (Category: c, Score: SmartSearchHelper.ScoreIndexedCategory(c, normQuery, queryTokens)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Take(4)
                .Select(x => x.Category)
                .ToList();

            var suggestions = snapshot.Categories
                .Select(c => c.Name)
                .Take(4)
                .ToList();

            return Results.Ok(new
            {
                query = raw,
                books = matchedBooks.Select(x => new
                {
                    id = x.Id,
                    title = x.Title,
                    author = x.AuthorName,
                    category = x.CategoryName,
                    year = x.PublicationYear,
                    coverImagePath = x.CoverImagePath,
                    availableQuantity = x.AvailableQuantity
                }),
                categories = matchedCategories.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    bookCount = c.BookCount
                }),
                suggestions
            });
        });
        WithPermission(books.MapPost("/", async ([FromBody] Book input, LibraryDbContext db, CancellationToken ct) =>
        {
            if (input.TotalQuantity < 0 || input.AvailableQuantity < 0 || input.AvailableQuantity > input.TotalQuantity)
                throw new DomainRuleException("book.quantity.invalid", "Số lượng sách không hợp lệ.");
            if (!IsSafeUrl(input.CoverImagePath))
                return ValidationProblem(new Dictionary<string, string[]> { ["coverImagePath"] = ["Đường dẫn ảnh bìa không hợp lệ."] });
            var refError = await ValidateBookReferencesAsync(db, input.CategoryId, input.AuthorId, input.PublisherId, input.ShelfId, ct);
            if (refError is not null) return refError;
            var book = new Book
            {
                Isbn = input.Isbn,
                Title = input.Title,
                Description = input.Description,
                Edition = input.Edition,
                Keywords = input.Keywords,
                PublicationYear = input.PublicationYear,
                PageCount = input.PageCount,
                Language = input.Language,
                Price = input.Price,
                TotalQuantity = input.TotalQuantity,
                AvailableQuantity = input.AvailableQuantity,
                MinimumAge = input.MinimumAge,
                CategoryId = input.CategoryId,
                AuthorId = input.AuthorId,
                PublisherId = input.PublisherId,
                ShelfId = input.ShelfId,
                CoverImagePath = NormalizeOptional(input.CoverImagePath),
                Status = input.AvailableQuantity > 0 ? BookStatus.Available : BookStatus.OutOfStock,
                IsDeleted = false,
                DeletedAt = null
            };
            db.Books.Add(book);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/books/{book.Id}", book);
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BookCreate);
        WithPermission(books.MapPut("/{id:int}", async (int id, [FromBody] Book input, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var item = await db.Books.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (item is null) return Results.NotFound();
            var before = new { item.Title, item.Isbn, item.TotalQuantity, item.AvailableQuantity, item.Price, item.Status };
            if (input.TotalQuantity < 0 || input.AvailableQuantity < 0 || input.AvailableQuantity > input.TotalQuantity)
                throw new DomainRuleException("book.quantity.invalid", "Số lượng sách không hợp lệ.");
            var activeOut = await (
                from d in db.BorrowDetails.AsNoTracking()
                join s in db.BorrowSlips.AsNoTracking() on d.BorrowSlipId equals s.Id
                where d.BookId == id
                    && (s.Status == BorrowStatus.Borrowing
                        || s.Status == BorrowStatus.Overdue
                        || s.Status == BorrowStatus.PendingExtension)
                select (int?)(d.Quantity - d.ReturnedQuantity)).SumAsync(ct) ?? 0;
            if (input.TotalQuantity - input.AvailableQuantity < activeOut)
                throw new DomainRuleException("book.quantity.in_use",
                    $"Hiện có {activeOut} bản đang được độc giả mượn, số lượng khả dụng không thể vượt quá {Math.Max(0, input.TotalQuantity - activeOut)}.");
            if (!IsSafeUrl(input.CoverImagePath))
                return ValidationProblem(new Dictionary<string, string[]> { ["coverImagePath"] = ["Đường dẫn ảnh bìa không hợp lệ."] });
            var refError = await ValidateBookReferencesAsync(db, input.CategoryId, input.AuthorId, input.PublisherId, input.ShelfId, ct);
            if (refError is not null) return refError;
            if (input.RowVersion is { Length: > 0 })
                db.Entry(item).Property(x => x.RowVersion).OriginalValue = input.RowVersion;
            item.Isbn = input.Isbn; item.Title = input.Title; item.Description = input.Description;
            item.Edition = input.Edition; item.Keywords = input.Keywords; item.PublicationYear = input.PublicationYear;
            item.PageCount = input.PageCount; item.Language = input.Language; item.Price = input.Price;
            item.TotalQuantity = input.TotalQuantity; item.AvailableQuantity = input.AvailableQuantity;
            item.MinimumAge = input.MinimumAge; item.CategoryId = input.CategoryId; item.AuthorId = input.AuthorId;
            item.PublisherId = input.PublisherId; item.ShelfId = input.ShelfId;
            if (item.Status is BookStatus.Available or BookStatus.OutOfStock)
                item.Status = item.AvailableQuantity > 0 ? BookStatus.Available : BookStatus.OutOfStock;
            item.CoverImagePath = NormalizeOptional(input.CoverImagePath);
            AuditHelper.Add(db, http, "Book.Update", "Book", item.Id,
                $"Cập nhật đầu sách '{item.Title}' (tồn {before.AvailableQuantity}/{before.TotalQuantity} → {item.AvailableQuantity}/{item.TotalQuantity}).",
                before,
                new { item.Title, item.Isbn, item.TotalQuantity, item.AvailableQuantity, item.Price, item.Status });
            await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BookEdit);

        WithPermission(books.MapGet("/{id:int}/lifecycle-impact", async (
            int id, IBookLifecycleService service, CancellationToken ct) =>
                Results.Ok(await service.GetImpactAsync(id, ct)))
            .RequireAuthorization("InternalOnly"), PermissionCodes.BookSuspend);
        WithPermission(books.MapPost("/{id:int}/suspend", async (
            int id,
            BookSuspensionRequest request,
            HttpContext http,
            LibraryDbContext db,
            IBookLifecycleService service,
            IPermissionService permissionService,
            CancellationToken ct) =>
        {
            var actor = AccountId(http.User);
            if (request.Type == BookSuspensionType.EmergencyRecall
                && !http.User.IsInRole("Administrator")
                && !await permissionService.HasAsync(actor, PermissionCodes.BookEmergencyRecall, ct))
                return Results.Forbid();
            var result = await service.SuspendAsync(new(
                id,
                actor,
                request.Type,
                request.Reason,
                request.RecallDeadline,
                RequireIdempotency(http)), ct);
            AuditHelper.Add(db, http, "Book.Suspend", "Book", id,
                $"Ngừng phục vụ sách #{id} ({request.Type.ToVietnamese()}): {request.Reason}",
                null, new { request.Type, request.Reason, request.RecallDeadline });
            await db.SaveChangesAsync(ct);
            return Results.Ok(result);
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BookSuspend);
        WithPermission(books.MapPost("/{id:int}/restore", async (
            int id,
            BookRestoreRequest request,
            HttpContext http,
            LibraryDbContext db,
            IBookLifecycleService service,
            CancellationToken ct) =>
        {
            var result = await service.RestoreAsync(new(
                id,
                AccountId(http.User),
                request.Reason,
                RequireIdempotency(http)), ct);
            AuditHelper.Add(db, http, "Book.Restore", "Book", id,
                $"Khôi phục phục vụ sách #{id}: {request.Reason}",
                null, new { request.Reason });
            await db.SaveChangesAsync(ct);
            return Results.Ok(result);
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BookRestore);
        WithPermission(books.MapPost("/{id:int}/complete-maintenance", async (
            int id,
            CompleteMaintenanceRequest request,
            HttpContext http,
            LibraryDbContext db,
            IBookLifecycleService service,
            CancellationToken ct) =>
        {
            var result = await service.CompleteMaintenanceAsync(new(
                id,
                AccountId(http.User),
                request.ActualTotalQuantity,
                request.AvailableQuantityAfterInspection,
                RequireIdempotency(http)), ct);
            AuditHelper.Add(db, http, "Book.CompleteMaintenance", "Book", id,
                $"Hoàn tất bảo trì sách #{id} (tổng {request.ActualTotalQuantity}, khả dụng {request.AvailableQuantityAfterInspection}).",
                null, request);
            await db.SaveChangesAsync(ct);
            return Results.Ok(result);
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BookCompleteMaintenance);
        books.MapDelete("/{id:int}/permanent", async (
            int id, HttpContext http, LibraryDbContext db, IBookLifecycleService service, CancellationToken ct) =>
        {
            var snap = await db.Books.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.Id, x.Title, x.Isbn }).SingleOrDefaultAsync(ct);
            await service.PermanentlyDeleteAsync(id, ct);
            AuditHelper.Add(db, http, "Book.DeletePermanent", "Book", id,
                $"Xóa vĩnh viễn đầu sách #{id} ({snap?.Title ?? "N/A"}).", snap, null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization("AdministratorOnly");

        WithAnyPermission(api.MapPost("/uploads/book-cover", (
            IFormFile file,
            IWebHostEnvironment environment,
            CancellationToken ct) =>
                SaveUploadedImageAsync(file, environment, "book-covers", "book", "Ảnh bìa", ct))
            .RequireAuthorization("InternalOnly").DisableAntiforgery(),
            PermissionCodes.BookCreate, PermissionCodes.BookEdit);

        WithPermission(api.MapPost("/uploads/category-image", (
            IFormFile file,
            IWebHostEnvironment environment,
            CancellationToken ct) =>
                SaveUploadedImageAsync(file, environment, "categories", "cat", "Ảnh danh mục", ct))
            .RequireAuthorization("InternalOnly").DisableAntiforgery(),
            PermissionCodes.CatalogManage);
    }

    private static void MapCirculation(RouteGroupBuilder api)
    {
        var borrow = api.MapGroup("/borrows").RequireAuthorization();
        borrow.MapPost("/", async (CreateBorrowRequest request, HttpContext http, LibraryDbContext db,
            IBorrowService service, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            return Results.Ok(await service.CreateAsync(new(readerId.Value, AccountId(http.User), request.Lines,
                request.Note, RequireIdempotency(http)), ct));
        });
        borrow.MapPost("/{id:int}/cancel", async (int id, HttpContext http, LibraryDbContext db,
            IBorrowService service, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            await service.CancelByReaderAsync(id, readerId.Value, ct);
            return Results.NoContent();
        });
        WithPermission(borrow.MapPost("/walk-in", async (
            WalkInBorrowRequest request,
            HttpContext http,
            LibraryDbContext db,
            IBorrowService service,
            CancellationToken ct) =>
        {
            var reader = await db.Readers.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == request.ReaderId && !x.IsDeleted, ct);
            if (reader is null) return Results.NotFound();
            var result = await service.CreateWalkInAsync(new(
                reader.Id,
                AccountId(http.User),
                request.Lines,
                string.IsNullOrWhiteSpace(request.Note) ? "Lập phiếu tại quầy" : request.Note.Trim(),
                request.DeliverImmediately,
                RequireIdempotency(http)), ct);
            return Results.Ok(new
            {
                id = result.Id,
                code = result.Code,
                status = result.Status
            });
        }).RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmPickup);
        WithPermission(borrow.MapPost("/{id:int}/approve", async (int id, IBorrowService service, CancellationToken ct) =>
            { await service.ApproveAsync(id, ct); return Results.NoContent(); }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowApprove);
        WithPermission(borrow.MapPost("/{id:int}/reject", async (int id, DecisionRequest request, IBorrowService service, CancellationToken ct) =>
            { await service.RejectAsync(id, request.Reason ?? "", ct); return Results.NoContent(); }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowApprove);
        WithPermission(borrow.MapPost("/{id:int}/pickup", async (int id, IBorrowService service, CancellationToken ct) =>
            { await service.ConfirmPickupAsync(id, ct); return Results.NoContent(); }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowConfirmPickup);
        WithPermission(borrow.MapPost("/{id:int}/deliver", async (int id, IBorrowService service, CancellationToken ct) =>
            { await service.ConfirmPickupAsync(id, ct); return Results.NoContent(); }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowConfirmPickup);
        borrow.MapPost("/details/{id:int}/extension", async (int id, ExtensionRequest request, HttpContext http,
            LibraryDbContext db, IBorrowService service, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            var ownsDetail = await (
                from detail in db.BorrowDetails
                join slip in db.BorrowSlips on detail.BorrowSlipId equals slip.Id
                where detail.Id == id && slip.ReaderId == readerId.Value
                select detail.Id).AnyAsync(ct);
            if (!ownsDetail) return Results.Forbid();
            await service.RequestExtensionAsync(id, request.Days, request.Reason, ct);
            return Results.Accepted();
        });
        WithPermission(borrow.MapPost("/details/{id:int}/extension/decision", async (int id, ExtensionDecision request, IBorrowService service, CancellationToken ct) =>
            { await service.DecideExtensionAsync(id, request.Approve, ct); return Results.NoContent(); }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowApproveExtension);
        WithPermission(borrow.MapPost("/{id:int}/returns", async (int id, ReturnRequest request, HttpContext http, IBorrowService service, CancellationToken ct) =>
            Results.Ok(await service.ReturnAsync(new(id, AccountId(http.User), request.Lines, RequireIdempotency(http)), ct)))
            .RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmReturn);

        var reservations = api.MapGroup("/reservations").RequireAuthorization();
        reservations.MapPost("/", async (ReservationRequest r, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            return await db.TransactionAsync<IResult>(async txCt =>
            {
                var lockedReader = await db.FindReaderForUpdateAsync(readerId.Value, txCt);
                if (lockedReader is null || lockedReader.IsDeleted) return Results.Forbid();
                var exists = await db.Reservations.AnyAsync(x => x.ReaderId == readerId.Value && x.BookId == r.BookId
                    && x.Status != ReservationStatus.Cancelled && x.Status != ReservationStatus.Completed
                    && x.Status != ReservationStatus.Expired && x.Status != ReservationStatus.Rejected, txCt);
                if (exists) throw new DomainRuleException("reservation.active", "Đã có đặt trước đang hoạt động.");
                if (!await db.Books.AnyAsync(x => x.Id == r.BookId && !x.IsDeleted
                    && (x.Status == BookStatus.Available || x.Status == BookStatus.OutOfStock), txCt))
                    throw new DomainRuleException("book.unavailable", "Sách không còn phục vụ đặt trước.");
                var item = new Reservation { ReaderId = readerId.Value, BookId = r.BookId, ReservedAt = DateTimeOffset.UtcNow, Note = r.Note };
                db.Add(item);
                await db.SaveChangesAsync(txCt);
                return Results.Created($"/api/v1/reservations/{item.Id}", item);
            }, ct);
        });
        reservations.MapPost("/{id:int}/cancel", async (int id, HttpContext http, LibraryDbContext db,
            IReservationService service, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            var reservation = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (reservation is null) return Results.NotFound();
            if (reservation.ReaderId != readerId.Value) return Results.Forbid();
            await service.UpdateStatusAsync(id, ReservationStatus.Cancelled, ct);
            return Results.NoContent();
        });
        WithPermission(reservations.MapPatch("/{id:int}/status", async (int id, StatusRequest<ReservationStatus> r,
            IReservationService service, CancellationToken ct) =>
        {
            await service.UpdateStatusAsync(id, r.Status, ct);
            return Results.NoContent();
        }).RequireAuthorization("InternalOnly"), PermissionCodes.ReservationManage);
        WithPermission(reservations.MapPost("/{id:int}/deliver", async (int id, HttpContext http,
            IReservationService service, CancellationToken ct) =>
                Results.Ok(await service.DeliverAsync(id, AccountId(http.User), ct)))
            .RequireAuthorization("InternalOnly"), PermissionCodes.ReservationManage);

        api.MapPost("/fines/{id:int}/pay", async (int id, PaymentRequest r, HttpContext http,
            IWebHostEnvironment environment, IConfiguration configuration,
            LibraryDbContext db, INotificationPublisher notifications, CancellationToken ct) =>
        {
            var allowSimulated = environment.IsDevelopment()
                || environment.IsEnvironment("Testing")
                || configuration.GetValue<bool>("Payments:AllowSimulatedReaderPayment");
            if (!allowSimulated)
                return Results.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Chưa hỗ trợ thanh toán tự xác nhận",
                    detail: "Vui lòng thanh toán khoản phạt trực tiếp tại quầy thủ thư hoặc qua cổng thanh toán được xác thực.");
            var txCode = r.TransactionCode?.Trim();
            if (string.IsNullOrWhiteSpace(txCode) || txCode.Length is < 3 or > 64)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["transactionCode"] = ["Mã giao dịch phải có từ 3 đến 64 ký tự."]
                });
            return await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                var reader = await db.Readers.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == fine.ReaderId
                        && x.UserAccountId == AccountId(http.User) && !x.IsDeleted, transactionCt);
                if (reader is null) return Results.Forbid();
                if (fine.Status is FineStatus.Paid or FineStatus.Waived or FineStatus.Cancelled)
                    throw new DomainRuleException("fine.status", "Khoản phạt không còn cho phép thanh toán.");
                if (r.Amount <= 0)
                    throw new DomainRuleException("fine.payment.amount", "Số tiền thanh toán phải lớn hơn 0.");
                var remaining = fine.Amount - fine.PaidAmount;
                if (r.Amount > remaining)
                    throw new DomainRuleException("fine.payment.exceeds_balance",
                        $"Số tiền vượt quá dư nợ {remaining:N0}đ.");

                fine.PaidAmount += r.Amount;
                fine.TransactionCode = txCode;
                fine.Status = fine.PaidAmount >= fine.Amount ? FineStatus.Paid : FineStatus.PartiallyPaid;
                if (fine.Status == FineStatus.Paid) fine.PaidAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(transactionCt);
                if (fine.Status == FineStatus.Paid)
                {
                    await notifications.PublishAsync(
                        reader.UserAccountId,
                        NotificationType.FinePaid,
                        "Đã thanh toán khoản phạt",
                        $"Khoản phạt {fine.Code} ({fine.Amount:N0}đ) đã được thanh toán hoàn tất.",
                        $"/me/fines/{fine.Id}",
                        $"fine-paid:{fine.Id}",
                        transactionCt);
                }
                return Results.NoContent();
            }, ct);
        }).RequireAuthorization();

        WithPermission(api.MapPost("/fines/{id:int}/collect", async (
            int id,
            StaffFineCollectRequest? request,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
            await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                if (fine.Status is FineStatus.Paid or FineStatus.Waived or FineStatus.Cancelled)
                    throw new DomainRuleException("fine.status", "Khoản phạt không còn cho phép thu tiền.");
                var remaining = fine.Amount - fine.PaidAmount;
                var amount = request?.Amount is > 0 ? request.Amount.Value : remaining;
                if (amount <= 0)
                    throw new DomainRuleException("fine.payment.amount", "Số tiền thanh toán phải lớn hơn 0.");
                if (amount > remaining)
                    throw new DomainRuleException("fine.payment.exceeds_balance",
                        $"Số tiền vượt quá dư nợ {remaining:N0}đ.");

                var before = new { fine.Status, fine.PaidAmount, fine.TransactionCode };
                fine.PaidAmount += amount;
                fine.PendingTransferAmount = null;
                fine.PendingTransferSubmittedAt = null;
                fine.TransactionCode = string.IsNullOrWhiteSpace(request?.TransactionCode)
                    ? $"QUAY-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}"
                    : request.TransactionCode.Trim();
                fine.Status = fine.PaidAmount >= fine.Amount ? FineStatus.Paid : FineStatus.PartiallyPaid;
                if (fine.Status == FineStatus.Paid) fine.PaidAt = DateTimeOffset.UtcNow;
                AuditHelper.Add(db, http, "Fine.Collect", "Fine", fine.Code,
                    $"Thu phạt tại quầy {amount:N0}đ cho khoản {fine.Code} (mã GD: {fine.TransactionCode}).",
                    before, new { fine.Status, fine.PaidAmount, fine.TransactionCode });
                await db.SaveChangesAsync(transactionCt);

                var readerAccountId = await db.Readers.AsNoTracking()
                    .Where(x => x.Id == fine.ReaderId && !x.IsDeleted)
                    .Select(x => (Guid?)x.UserAccountId)
                    .SingleOrDefaultAsync(transactionCt);
                if (readerAccountId.HasValue && fine.Status == FineStatus.Paid)
                {
                    await notifications.PublishAsync(
                        readerAccountId.Value,
                        NotificationType.FinePaid,
                        "Thủ thư đã xác nhận thu phạt",
                        $"Khoản phạt {fine.Code} ({fine.Amount:N0}đ) đã được thanh toán tại quầy.",
                        $"/me/fines/{fine.Id}",
                        $"fine-paid:{fine.Id}",
                        transactionCt);
                }
                return Results.Ok(new
                {
                    id = fine.Id,
                    status = fine.Status,
                    paidAmount = fine.PaidAmount,
                    remaining = fine.Amount - fine.PaidAmount
                });
            }, ct)).RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmReturn);

        api.MapPost("/fines/{id:int}/submit-transfer", async (
            int id,
            SubmitTransferRequest r,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
        {
            var txCode = r.TransactionCode?.Trim();
            if (string.IsNullOrWhiteSpace(txCode) || txCode.Length is < 3 or > 64)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["transactionCode"] = ["Vui lòng nhập mã giao dịch chuyển khoản từ 3 đến 64 ký tự."]
                });
            return await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                var reader = await db.Readers.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == fine.ReaderId
                        && x.UserAccountId == AccountId(http.User) && !x.IsDeleted, transactionCt);
                if (reader is null) return Results.Forbid();
                if (fine.Status is FineStatus.Paid or FineStatus.Waived or FineStatus.Cancelled)
                    throw new DomainRuleException("fine.status", "Khoản phạt không còn cho phép gửi xác nhận chuyển khoản.");
                var remaining = fine.Amount - fine.PaidAmount;
                var amount = r.Amount is > 0 ? r.Amount.Value : remaining;
                if (amount <= 0 || amount > remaining)
                    throw new DomainRuleException("fine.payment.amount", $"Số tiền chuyển khoản phải lớn hơn 0 và không vượt quá {remaining:N0}đ.");

                var before = new { fine.Status, fine.PendingTransferAmount, fine.TransactionCode };
                fine.PendingTransferAmount = amount;
                fine.PendingTransferSubmittedAt = DateTimeOffset.UtcNow;
                fine.TransactionCode = txCode;
                fine.Status = FineStatus.PendingApproval;
                AuditHelper.Add(db, http, "Fine.SubmitTransfer", "Fine", fine.Code,
                    $"Độc giả {reader.FullName} báo đã chuyển khoản VietQR {amount:N0}đ cho khoản {fine.Code} (Mã GD: {txCode}).",
                    before, new { fine.Status, fine.PendingTransferAmount, fine.TransactionCode });
                await db.SaveChangesAsync(transactionCt);

                var staffAccountIds = await db.StaffAccounts.AsNoTracking()
                    .Select(x => x.UserAccountId).Take(10).ToListAsync(transactionCt);
                foreach (var staffId in staffAccountIds)
                {
                    await notifications.PublishAsync(
                        staffId,
                        NotificationType.FineUpdated,
                        "Yêu cầu xác nhận chuyển khoản VietQR",
                        $"{reader.FullName} báo đã chuyển {amount:N0}đ cho khoản phạt {fine.Code} (GD: {txCode}).",
                        $"/admin/circulation?q={Uri.EscapeDataString(fine.Code)}#fines",
                        $"fine-transfer:{fine.Id}:{txCode}",
                        transactionCt);
                }

                return Results.Ok(new
                {
                    id = fine.Id,
                    status = fine.Status,
                    pendingTransferAmount = fine.PendingTransferAmount,
                    transactionCode = fine.TransactionCode
                });
            }, ct);
        }).RequireAuthorization();

        WithPermission(api.MapPost("/fines/{id:int}/approve-transfer", async (
            int id,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
            await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                if (fine.Status != FineStatus.PendingApproval)
                    throw new DomainRuleException("fine.status", "Khoản phạt này không ở trạng thái chờ xác nhận chuyển khoản.");

                var remaining = Math.Max(0m, fine.Amount - fine.PaidAmount);
                var amount = fine.PendingTransferAmount is > 0 ? Math.Min(remaining, fine.PendingTransferAmount.Value) : remaining;
                var before = new { fine.Status, fine.PaidAmount, fine.PendingTransferAmount, fine.TransactionCode };

                fine.PaidAmount += amount;
                fine.PendingTransferAmount = null;
                fine.PendingTransferSubmittedAt = null;
                fine.Status = fine.PaidAmount >= fine.Amount ? FineStatus.Paid : FineStatus.PartiallyPaid;
                if (fine.Status == FineStatus.Paid) fine.PaidAt = DateTimeOffset.UtcNow;

                AuditHelper.Add(db, http, "Fine.ApproveTransfer", "Fine", fine.Code,
                    $"Xác nhận đã nhận chuyển khoản VietQR {amount:N0}đ cho khoản {fine.Code} (Mã GD: {fine.TransactionCode}).",
                    before, new { fine.Status, fine.PaidAmount, fine.TransactionCode });
                await db.SaveChangesAsync(transactionCt);

                var readerAccountId = await db.Readers.AsNoTracking()
                    .Where(x => x.Id == fine.ReaderId && !x.IsDeleted)
                    .Select(x => (Guid?)x.UserAccountId)
                    .SingleOrDefaultAsync(transactionCt);
                if (readerAccountId.HasValue)
                {
                    await notifications.PublishAsync(
                        readerAccountId.Value,
                        NotificationType.FinePaid,
                        "Đã xác nhận chuyển khoản VietQR",
                        $"Thủ thư đã xác nhận giao dịch {fine.TransactionCode} ({amount:N0}đ) cho khoản phạt {fine.Code}.",
                        $"/me/fines/{fine.Id}",
                        $"fine-vietqr-ok:{fine.Id}:{fine.PaidAmount:0}",
                        transactionCt);
                }
                return Results.Ok(new
                {
                    id = fine.Id,
                    status = fine.Status,
                    paidAmount = fine.PaidAmount,
                    remaining = fine.Amount - fine.PaidAmount
                });
            }, ct)).RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmReturn);

        WithPermission(api.MapPost("/fines/{id:int}/reject-transfer", async (
            int id,
            DecisionRequest? request,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
            await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                if (fine.Status != FineStatus.PendingApproval)
                    throw new DomainRuleException("fine.status", "Khoản phạt này không ở trạng thái chờ xác nhận chuyển khoản.");

                var reason = string.IsNullOrWhiteSpace(request?.Reason)
                    ? "Chưa đối soát được giao dịch chuyển khoản trên sao kê."
                    : request.Reason.Trim();
                var before = new { fine.Status, fine.PendingTransferAmount, fine.TransactionCode };

                fine.Status = fine.PaidAmount > 0 ? FineStatus.PartiallyPaid : FineStatus.Unpaid;
                fine.PendingTransferAmount = null;
                fine.PendingTransferSubmittedAt = null;
                AuditHelper.Add(db, http, "Fine.RejectTransfer", "Fine", fine.Code,
                    $"Từ chối xác nhận chuyển khoản VietQR cho khoản {fine.Code}: {reason}",
                    before, new { fine.Status, reason });
                await db.SaveChangesAsync(transactionCt);

                var readerAccountId = await db.Readers.AsNoTracking()
                    .Where(x => x.Id == fine.ReaderId && !x.IsDeleted)
                    .Select(x => (Guid?)x.UserAccountId)
                    .SingleOrDefaultAsync(transactionCt);
                if (readerAccountId.HasValue)
                {
                    await notifications.PublishAsync(
                        readerAccountId.Value,
                        NotificationType.FineUpdated,
                        "Chưa xác nhận được chuyển khoản VietQR",
                        $"Khoản phạt {fine.Code} chưa thể đối soát: {reason}",
                        $"/me/fines/{fine.Id}",
                        $"fine-vietqr-rej:{fine.Id}:{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}",
                        transactionCt);
                }
                return Results.Ok(new { id = fine.Id, status = fine.Status });
            }, ct)).RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmReturn);

        WithPermission(api.MapPost("/fines/{id:int}/waive", async (
            int id,
            DecisionRequest? request,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
            await db.TransactionAsync<IResult>(async transactionCt =>
            {
                var fine = await db.Fines
                    .FromSqlInterpolated($"SELECT * FROM [Fines] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
                    .SingleOrDefaultAsync(transactionCt);
                if (fine is null) return Results.NotFound();
                if (fine.Status is FineStatus.Paid or FineStatus.Waived or FineStatus.Cancelled)
                    throw new DomainRuleException("fine.status", "Khoản phạt này không thể miễn giảm.");

                var before = new { fine.Status, fine.Amount, fine.PaidAmount, fine.Reason };
                fine.Status = FineStatus.Waived;
                fine.PendingTransferAmount = null;
                fine.PendingTransferSubmittedAt = null;
                var actor = http.User.Identity?.Name ?? AccountId(http.User).ToString();
                var reasonText = string.IsNullOrWhiteSpace(request?.Reason) ? null : request.Reason.Trim();
                var waiveNote = reasonText is null
                    ? $"Miễn phạt bởi {actor}"
                    : $"Miễn phạt ({actor}): {reasonText}";
                fine.Reason = string.IsNullOrWhiteSpace(fine.Reason)
                    ? waiveNote
                    : $"{fine.Reason} · {waiveNote}";
                AuditHelper.Add(db, http, "Fine.Waive", "Fine", fine.Code,
                    $"Miễn toàn bộ dư nợ {(fine.Amount - fine.PaidAmount):N0}đ cho khoản phạt {fine.Code}.",
                    before, new { fine.Status, fine.Reason });
                await db.SaveChangesAsync(transactionCt);

                var readerAccountId = await db.Readers.AsNoTracking()
                    .Where(x => x.Id == fine.ReaderId && !x.IsDeleted)
                    .Select(x => (Guid?)x.UserAccountId)
                    .SingleOrDefaultAsync(transactionCt);
                if (readerAccountId.HasValue)
                {
                    await notifications.PublishAsync(
                        readerAccountId.Value,
                        NotificationType.FineWaived,
                        "Khoản phạt đã được miễn",
                        $"Khoản phạt {fine.Code} đã được thư viện miễn giảm.",
                        $"/me/fines/{fine.Id}",
                        $"fine-waived:{fine.Id}",
                        transactionCt);
                }
                return Results.Ok(new { id = fine.Id, status = fine.Status });
            }, ct)).RequireAuthorization("InternalOnly"), PermissionCodes.BorrowConfirmReturn);

        WithAnyPermission(api.MapGet("/circulation/lookup", async (string? code, LibraryDbContext db, CancellationToken ct) =>
        {
            var raw = code?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return Results.BadRequest(new { detail = "Vui lòng nhập hoặc quét mã phiếu, thẻ độc giả hoặc ISBN." });

            string? hintKind = null;
            var value = raw;
            if (raw.StartsWith("LH:SLIP:", StringComparison.OrdinalIgnoreCase))
            {
                hintKind = "slip";
                value = raw["LH:SLIP:".Length..].Trim();
            }
            else if (raw.StartsWith("LH:READER:", StringComparison.OrdinalIgnoreCase))
            {
                hintKind = "reader";
                value = raw["LH:READER:".Length..].Trim();
            }
            else if (raw.StartsWith("LH:BOOK:", StringComparison.OrdinalIgnoreCase))
            {
                hintKind = "book";
                value = raw["LH:BOOK:".Length..].Trim();
            }

            if (hintKind is null or "slip")
            {
                var slip = await db.BorrowSlips.AsNoTracking()
                    .Include(x => x.Reader)
                    .SingleOrDefaultAsync(x => x.Code == value, ct);
                if (slip is not null)
                {
                    return Results.Ok(new
                    {
                        kind = "slip",
                        id = slip.Id,
                        code = slip.Code,
                        status = slip.Status.ToVietnamese(),
                        readerName = slip.Reader?.FullName,
                        readerCode = slip.Reader?.ReaderCode,
                        totalBooks = slip.TotalBooks,
                        redirectUrl = $"/admin/circulation?q={Uri.EscapeDataString(slip.Code)}&borrowStatus={(int)slip.Status}"
                    });
                }
            }

            if (hintKind is null or "reader")
            {
                var reader = await db.Readers.AsNoTracking()
                    .SingleOrDefaultAsync(x => !x.IsDeleted && (x.ReaderCode == value || x.Email == value), ct);
                if (reader is not null)
                {
                    var activeBorrows = await db.BorrowSlips.AsNoTracking()
                        .CountAsync(x => x.ReaderId == reader.Id
                            && (x.Status == BorrowStatus.Borrowing || x.Status == BorrowStatus.Overdue || x.Status == BorrowStatus.PendingExtension), ct);
                    var unpaidFines = await db.GetReaderUnpaidFineBalanceAsync(reader.Id, ct);
                    return Results.Ok(new
                    {
                        kind = "reader",
                        id = reader.Id,
                        code = reader.ReaderCode,
                        fullName = reader.FullName,
                        email = reader.Email,
                        expiresOn = reader.ExpiresOn.ToString("dd/MM/yyyy"),
                        activeBorrows,
                        unpaidFines,
                        filterUrl = $"/admin/circulation?q={Uri.EscapeDataString(reader.FullName)}"
                    });
                }
            }

            if (hintKind is null or "book")
            {
                var book = await db.Books.AsNoTracking()
                    .Include(x => x.Author)
                    .SingleOrDefaultAsync(x => !x.IsDeleted && x.Isbn == value, ct);
                if (book is not null)
                {
                    return Results.Ok(new
                    {
                        kind = "book",
                        id = book.Id,
                        isbn = book.Isbn,
                        title = book.Title,
                        author = book.Author?.Name,
                        availableQuantity = book.AvailableQuantity,
                        totalQuantity = book.TotalQuantity,
                        status = book.Status.ToVietnamese(),
                        detailUrl = $"/books/{book.Id}"
                    });
                }
            }

            return Results.NotFound(new { detail = $"Không tìm thấy phiếu mượn, độc giả hay sách khớp mã “{value}”." });
        }).RequireAuthorization("InternalOnly"),
            PermissionCodes.BorrowApprove,
            PermissionCodes.BorrowConfirmPickup,
            PermissionCodes.BorrowConfirmReturn);
    }

    private static void MapCommunity(RouteGroupBuilder api)
    {
        api.MapPut("/me/profile", async (
            ReaderProfileUpdateRequest request,
            HttpContext http,
            LibraryDbContext db,
            UserManager<LibraryUser> users,
            CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (!VietnameseValidation.IsFullName(request.FullName))
                throw new DomainRuleException("reader.name.invalid", "Họ tên độc giả không hợp lệ.");
            if (!string.IsNullOrWhiteSpace(request.Phone) && !VietnameseValidation.IsPhone(request.Phone))
                throw new DomainRuleException("reader.phone.invalid", "Số điện thoại Việt Nam không hợp lệ.");
            if (request.Bio?.Trim().Length > 500)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["bio"] = ["Giới thiệu không được vượt quá 500 ký tự."]
                });

            var reader = await db.Readers.FindAsync([readerId.Value], ct);
            if (reader is null || reader.IsDeleted) return Results.NotFound();
            reader.FullName = VietnameseValidation.Normalize(request.FullName);
            reader.Phone = string.IsNullOrWhiteSpace(request.Phone)
                ? null
                : request.Phone.Replace(" ", "");
            reader.Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
            reader.Bio = string.IsNullOrWhiteSpace(request.Bio) ? null : request.Bio.Trim();
            var account = await users.FindByIdAsync(reader.UserAccountId.ToString());
            if (account is not null)
            {
                account.DisplayName = reader.FullName;
                var identityResult = await users.UpdateAsync(account);
                if (!identityResult.Succeeded)
                    return ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["profile"] = ["Không thể cập nhật hồ sơ lúc này. Vui lòng thử lại."]
                    });
            }
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();

        api.MapPost("/me/password", async (
            ChangePasswordRequest request,
            HttpContext http,
            UserManager<LibraryUser> users,
            SignInManager<LibraryUser> signIn) =>
        {
            if (string.IsNullOrWhiteSpace(request.CurrentPassword) || string.IsNullOrWhiteSpace(request.NewPassword))
                return ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Vui lòng nhập đầy đủ mật khẩu hiện tại và mật khẩu mới."] });
            if (request.NewPassword != request.ConfirmPassword)
                return ValidationProblem(new Dictionary<string, string[]> { ["confirmPassword"] = ["Xác nhận mật khẩu mới không khớp."] });
            var user = await users.GetUserAsync(http.User);
            if (user is null) return Results.Unauthorized();
            var change = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (!change.Succeeded)
            {
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["currentPassword"] = change.Errors.Select(e => e.Description).ToArray()
                });
            }
            user.MustChangePassword = false;
            await users.UpdateAsync(user);
            await signIn.RefreshSignInAsync(user);
            return Results.NoContent();
        }).RequireAuthorization();

        api.MapPut("/me/featured-books", async (
            FeaturedBooksRequest request,
            HttpContext http,
            LibraryDbContext db,
            CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (request.BookIds.Count > 4 || request.BookIds.Distinct().Count() != request.BookIds.Count)
                return ValidationProblem(new Dictionary<string, string[]> { ["bookIds"] = ["Chọn tối đa 4 sách khác nhau."] });
            return await db.TransactionAsync<IResult>(async txCt =>
            {
                var validCount = await db.Books.CountAsync(x => request.BookIds.Contains(x.Id) && !x.IsDeleted, txCt);
                if (validCount != request.BookIds.Count)
                    return ValidationProblem(new Dictionary<string, string[]> { ["bookIds"] = ["Có đầu sách không còn tồn tại."] });
                await db.ReaderFeaturedBooks.Where(x => x.ReaderId == readerId.Value).ExecuteDeleteAsync(txCt);
                for (var i = 0; i < request.BookIds.Count; i++)
                    db.Add(new ReaderFeaturedBook { ReaderId = readerId.Value, BookId = request.BookIds[i], DisplayOrder = i + 1 });
                await db.SaveChangesAsync(txCt);
                return Results.NoContent();
            }, ct);
        }).RequireAuthorization();

        api.MapPost("/books/{bookId:int}/favorite", async (int bookId, HttpContext http,
            LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (!await db.Books.AnyAsync(x => x.Id == bookId && !x.IsDeleted, ct))
                return Results.NotFound();
            var old = await db.BookFavorites.SingleOrDefaultAsync(
                x => x.BookId == bookId && x.ReaderId == readerId.Value, ct);
            if (old is null) db.Add(new BookFavorite { BookId = bookId, ReaderId = readerId.Value }); else db.Remove(old);
            await db.SaveChangesAsync(ct); return Results.Ok(new { favorite = old is null });
        }).RequireAuthorization();
        api.MapPost("/books/{bookId:int}/ratings", async (int bookId, RatingRequest r, HttpContext http,
            LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (r.Stars is < 1 or > 5) return ValidationProblem(new Dictionary<string, string[]> { ["stars"] = ["Số sao từ 1 đến 5."] });
            if (r.Review?.Trim().Length > 2_000)
                return ValidationProblem(new Dictionary<string, string[]> { ["review"] = ["Nội dung đánh giá không được vượt quá 2.000 ký tự."] });
            if (!await db.Books.AnyAsync(x => x.Id == bookId && !x.IsDeleted, ct))
                return Results.NotFound();
            var item = await db.BookRatings.SingleOrDefaultAsync(
                x => x.BookId == bookId && x.ReaderId == readerId.Value, ct);
            if (item is null) db.Add(new BookRating { BookId = bookId, ReaderId = readerId.Value, Stars = r.Stars, Review = r.Review });
            else { item.Stars = r.Stars; item.Review = r.Review; }
            await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAuthorization();
        api.MapPost("/books/{bookId:int}/comments", async (int bookId, CommentRequest r, HttpContext http,
            LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            var reader = await db.Readers.FindAsync([readerId.Value], ct);
            if (reader is null || reader.CommentLockMode == CommentLockMode.Permanent
                || reader.CommentBlockedUntil > DateTimeOffset.UtcNow) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(r.Content) || r.Content.Trim().Length > 2_000)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["content"] = ["Bình luận phải có từ 1 đến 2.000 ký tự."]
                });
            if (!await db.Books.AnyAsync(x => x.Id == bookId && !x.IsDeleted, ct))
                return Results.NotFound();
            if (r.ParentId.HasValue && !await db.BookComments.AnyAsync(
                    x => x.Id == r.ParentId.Value && x.BookId == bookId && !x.IsDeleted, ct))
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["parentId"] = ["Bình luận cha không thuộc sách này."]
                });
            var item = new BookComment { BookId = bookId, ReaderId = readerId.Value, ParentCommentId = r.ParentId, Content = r.Content.Trim() };
            db.Add(item); await db.SaveChangesAsync(ct); return Results.Created($"/api/v1/comments/{item.Id}", item);
        }).RequireAuthorization();
        api.MapPost("/reading/{bookId:int}", async (int bookId, ReadingRequest r, HttpContext http,
            LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            var pageCount = await db.Books.Where(x => x.Id == bookId && !x.IsDeleted)
                .Select(x => (int?)x.PageCount).SingleOrDefaultAsync(ct);
            if (!pageCount.HasValue) return Results.NotFound();
            var totalPages = r.TotalPages > 0 ? r.TotalPages : pageCount.Value;
            if (totalPages <= 0 || r.CurrentPage < 1 || r.CurrentPage > totalPages)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["currentPage"] = ["Trang hiện tại phải nằm trong tổng số trang."]
                });
            var item = await db.ReadingHistories.SingleOrDefaultAsync(
                x => x.BookId == bookId && x.ReaderId == readerId.Value, ct);
            item ??= new ReadingHistory { BookId = bookId, ReaderId = readerId.Value, StartedAt = DateTimeOffset.UtcNow };
            item.CurrentPage = r.CurrentPage; item.TotalPages = totalPages; item.LastReadAt = DateTimeOffset.UtcNow;
            if (item.Id == 0) db.Add(item); await db.SaveChangesAsync(ct); return Results.NoContent();
        }).RequireAuthorization();

        api.MapPost("/comments/{commentId:int}/like", async (int commentId, HttpContext http,
            LibraryDbContext db, CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (!await db.BookComments.AnyAsync(x => x.Id == commentId && !x.IsDeleted, ct))
                return Results.NotFound();
            var existing = await db.BookCommentLikes.SingleOrDefaultAsync(
                x => x.BookCommentId == commentId && x.ReaderId == readerId.Value, ct);
            if (existing is null) db.Add(new BookCommentLike { BookCommentId = commentId, ReaderId = readerId.Value });
            else db.Remove(existing);
            await db.SaveChangesAsync(ct);
            var likes = await db.BookCommentLikes.CountAsync(x => x.BookCommentId == commentId, ct);
            return Results.Ok(new { liked = existing is null, likes });
        }).RequireAuthorization();

        api.MapPost("/readers/{profileOwnerId:int}/profile-comments", async (
            int profileOwnerId,
            CommentRequest r,
            HttpContext http,
            LibraryDbContext db,
            CancellationToken ct) =>
        {
            var authorId = await ReaderIdAsync(http.User, db, ct);
            if (!authorId.HasValue) return Results.Forbid();
            var author = await db.Readers.FindAsync([authorId.Value], ct);
            if (author is null || author.CommentLockMode == CommentLockMode.Permanent
                || author.CommentBlockedUntil > DateTimeOffset.UtcNow)
                return Results.Forbid();
            if (!await db.Readers.AnyAsync(x => x.Id == profileOwnerId && !x.IsDeleted, ct))
                return Results.NotFound();
            if (string.IsNullOrWhiteSpace(r.Content) || r.Content.Trim().Length > 1_000)
                return ValidationProblem(new Dictionary<string, string[]> { ["content"] = ["Lời nhắn phải từ 1 đến 1.000 ký tự."] });
            var item = new ProfileComment { ProfileOwnerId = profileOwnerId, AuthorId = authorId.Value, Content = r.Content.Trim() };
            db.Add(item);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/readers/{profileOwnerId}", item);
        }).RequireAuthorization();

        api.MapPost("/comments/report", async (
            CommentReportRequest request,
            HttpContext http,
            LibraryDbContext db,
            CancellationToken ct) =>
        {
            var reporterId = await ReaderIdAsync(http.User, db, ct);
            if (!reporterId.HasValue) return Results.Forbid();
            if ((request.BookCommentId.HasValue && request.ProfileCommentId.HasValue)
                || (!request.BookCommentId.HasValue && !request.ProfileCommentId.HasValue))
                return ValidationProblem(new Dictionary<string, string[]> { ["target"] = ["Cần chọn một bình luận hợp lệ để báo cáo."] });
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
                return ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["Vui lòng nhập lý do báo cáo (tối đa 500 ký tự)."] });

            int reportedUserId;
            if (request.BookCommentId.HasValue)
            {
                var comment = await db.BookComments.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == request.BookCommentId.Value && !x.IsDeleted, ct);
                if (comment is null) return Results.NotFound();
                reportedUserId = comment.ReaderId;
            }
            else
            {
                var comment = await db.ProfileComments.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == request.ProfileCommentId!.Value && !x.IsDeleted, ct);
                if (comment is null) return Results.NotFound();
                reportedUserId = comment.AuthorId;
            }
            if (reportedUserId == reporterId.Value)
                throw new DomainRuleException("report.self", "Không thể tự báo cáo bình luận của chính bạn.");

            var duplicate = await db.CommentReports.AnyAsync(x =>
                x.ReporterId == reporterId.Value
                && x.Status == ReportStatus.Pending
                && x.BookCommentId == request.BookCommentId
                && x.ProfileCommentId == request.ProfileCommentId, ct);
            if (duplicate)
                throw new DomainRuleException("report.duplicate", "Bạn đã gửi báo cáo cho bình luận này.");

            var report = new CommentReport
            {
                ReporterId = reporterId.Value,
                ReportedUserId = reportedUserId,
                BookCommentId = request.BookCommentId,
                ProfileCommentId = request.ProfileCommentId,
                Reason = request.Reason.Trim(),
                Status = ReportStatus.Pending
            };
            db.Add(report);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/moderation/reports/{report.Id}", new { id = report.Id });
        }).RequireAuthorization();

        var moderation = api.MapGroup("/moderation").RequireAuthorization("InternalOnly");
        WithAnyPermission(moderation.MapPost("/reports/{id:int}/resolve", async (
            int id,
            ModerationActionRequest request,
            HttpContext http,
            LibraryDbContext db,
            CancellationToken ct) =>
        {
            var report = await db.CommentReports.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (report is null) return Results.NotFound();
            if (request.HideComment)
            {
                if (report.BookCommentId.HasValue)
                {
                    var bc = await db.BookComments.SingleOrDefaultAsync(x => x.Id == report.BookCommentId.Value, ct);
                    if (bc is not null) { bc.IsDeleted = true; bc.DeletedAt = DateTimeOffset.UtcNow; }
                }
                if (report.ProfileCommentId.HasValue)
                {
                    var pc = await db.ProfileComments.SingleOrDefaultAsync(x => x.Id == report.ProfileCommentId.Value, ct);
                    if (pc is not null) { pc.IsDeleted = true; pc.DeletedAt = DateTimeOffset.UtcNow; }
                }
            }
            if (request.LockReaderDays is > 0)
            {
                var reader = await db.Readers.SingleOrDefaultAsync(x => x.Id == report.ReportedUserId, ct);
                if (reader is not null)
                {
                    reader.CommentLockMode = CommentLockMode.Temporary;
                    reader.CommentBlockedUntil = DateTimeOffset.UtcNow.AddDays(request.LockReaderDays.Value);
                }
            }
            report.Status = ReportStatus.Resolved;
            report.ReviewedByAccountId = AccountId(http.User);
            report.Resolution = string.IsNullOrWhiteSpace(request.Resolution)
                ? (request.HideComment ? "Đã ẩn bình luận vi phạm" : "Đã xử lý báo cáo")
                : request.Resolution.Trim();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }), PermissionCodes.ReaderEdit, PermissionCodes.SupportClaim);
        WithAnyPermission(moderation.MapPost("/reports/{id:int}/reject", async (
            int id,
            DecisionRequest? request,
            HttpContext http,
            LibraryDbContext db,
            CancellationToken ct) =>
        {
            var report = await db.CommentReports.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (report is null) return Results.NotFound();
            report.Status = ReportStatus.Rejected;
            report.ReviewedByAccountId = AccountId(http.User);
            report.Resolution = string.IsNullOrWhiteSpace(request?.Reason) ? "Không vi phạm nội quy" : request.Reason.Trim();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }), PermissionCodes.ReaderEdit, PermissionCodes.SupportClaim);
    }

    private static void MapSupport(RouteGroupBuilder api)
    {
        api.MapGet("/help/topics", (IQuickHelpService help) => Results.Ok(help.GetTopics()));
        api.MapPost("/help/chat", async (
            ChatRequest request,
            HttpContext http,
            LibraryDbContext db,
            GeminiChatbotService chatbot,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Trim().Length > 1000)
                return ValidationProblem(new Dictionary<string, string[]> { ["question"] = ["Câu hỏi phải từ 1 đến 1.000 ký tự."] });

            int? readerId = null;
            if (http.User.Identity?.IsAuthenticated == true && !IsInternal(http.User))
                readerId = await ReaderIdAsync(http.User, db, ct);

            return Results.Ok(await chatbot.ReplyAsync(request.Question, request.History, readerId, ct));
        });
        api.MapGet("/share", (string url) =>
        {
            var encoded = Uri.EscapeDataString(url);
            return Results.Ok(new
            {
                facebook = $"https://www.facebook.com/sharer/sharer.php?u={encoded}",
                x = $"https://twitter.com/intent/tweet?url={encoded}",
                email = $"mailto:?body={encoded}"
            });
        });
        var support = api.MapGroup("/support").RequireAuthorization();
        support.MapGet("/tickets", async (HttpContext http, LibraryDbContext db,
            IPermissionService permissionService, CancellationToken ct) =>
        {
            var query = db.SupportTickets.AsNoTracking().Include(x => x.Messages).AsQueryable();
            if (IsInternal(http.User))
            {
                if (!http.User.IsInRole("Administrator")
                    && !await permissionService.HasAsync(AccountId(http.User), PermissionCodes.SupportClaim, ct))
                    return Results.Forbid();
            }
            else
            {
                var readerId = await ReaderIdAsync(http.User, db, ct);
                if (!readerId.HasValue) return Results.Forbid();
                query = query.Where(x => x.ReaderId == readerId.Value);
            }
            return Results.Ok(await query.OrderByDescending(x => x.LastMessageAt).Take(200).ToListAsync(ct));
        });
        support.MapGet("/tickets/{id:int}", async (int id, HttpContext http, LibraryDbContext db,
            IPermissionService permissionService, CancellationToken ct) =>
        {
            var ticket = await db.SupportTickets.AsNoTracking().Include(x => x.Messages)
                .SingleOrDefaultAsync(x => x.Id == id, ct);
            if (ticket is null) return Results.NotFound();
            if (IsInternal(http.User))
            {
                if (!http.User.IsInRole("Administrator")
                    && !await permissionService.HasAsync(AccountId(http.User), PermissionCodes.SupportClaim, ct))
                    return Results.Forbid();
            }
            else
            {
                var readerId = await ReaderIdAsync(http.User, db, ct);
                if (!readerId.HasValue || ticket.ReaderId != readerId.Value) return Results.Forbid();
            }
            return Results.Ok(ticket);
        });
        support.MapPost("/tickets", async (
            TicketRequest r,
            HttpContext http,
            LibraryDbContext db,
            INotificationPublisher notifications,
            CancellationToken ct) =>
        {
            var readerId = await ReaderIdAsync(http.User, db, ct);
            if (!readerId.HasValue) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(r.Subject) || string.IsNullOrWhiteSpace(r.Message)
                || r.Subject.Trim().Length > 200 || r.Message.Trim().Length > 4_000)
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ticket"] = ["Chủ đề và nội dung là bắt buộc; nội dung tối đa 4.000 ký tự."]
                });
            var trimmedMessage = r.Message.Trim();
            var item = new SupportTicket
            {
                Code = $"TK-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..21].ToUpperInvariant(),
                ReaderId = readerId.Value,
                Subject = r.Subject.Trim(),
                LastMessageAt = DateTimeOffset.UtcNow,
                UnreadByStaff = true
            };
            item.Messages.Add(new SupportMessage
            {
                SenderAccountId = AccountId(http.User),
                SenderType = SupportSenderType.Reader,
                Content = trimmedMessage
            });
            db.Add(item);
            await db.SaveChangesAsync(ct);

            var readerName = await db.Readers.AsNoTracking()
                .Where(x => x.Id == readerId.Value)
                .Select(x => x.FullName)
                .SingleOrDefaultAsync(ct) ?? "Độc giả";
            var preview = trimmedMessage.Length > 180 ? trimmedMessage[..180] + "…" : trimmedMessage;
            var staffAccountIds = await db.StaffAccounts.AsNoTracking()
                .Select(x => x.UserAccountId)
                .Distinct()
                .Take(20)
                .ToListAsync(ct);
            foreach (var staffId in staffAccountIds)
            {
                await notifications.PublishAsync(
                    staffId,
                    NotificationType.SupportTicketCreated,
                    $"Yêu cầu hỗ trợ mới từ {readerName} ({item.Code})",
                    preview,
                    $"/admin/support?ticketId={item.Id}",
                    $"support-ticket:{item.Id}",
                    ct);
            }

            return Results.Created($"/api/v1/support/tickets/{item.Id}", item);
        });
        support.MapPost("/tickets/{id:int}/messages", async (int id, MessageRequest r, HttpContext http,
            LibraryDbContext db, IHubContext<SupportHub> hub, IPermissionService permissionService,
            CancellationToken ct) =>
        {
            var ticket = await db.SupportTickets.FindAsync([id], ct); if (ticket is null) return Results.NotFound();
            var sender = AccountId(http.User);
            var internalAccount = IsInternal(http.User);
            if (internalAccount && !http.User.IsInRole("Administrator")
                && !await permissionService.HasAsync(sender, PermissionCodes.SupportClaim, ct))
                return Results.Forbid();
            if (!internalAccount)
            {
                var readerId = await ReaderIdAsync(http.User, db, ct);
                if (!readerId.HasValue || ticket.ReaderId != readerId.Value) return Results.Forbid();
            }
            if (ticket.Status == SupportTicketStatus.Closed)
                throw new DomainRuleException("ticket.closed", "Yêu cầu hỗ trợ đã đóng, không thể gửi thêm tin nhắn.");
            if (string.IsNullOrWhiteSpace(r.Content) || r.Content.Trim().Length > 4_000)
                return ValidationProblem(new Dictionary<string, string[]> { ["content"] = ["Nội dung phải từ 1 đến 4.000 ký tự."] });
            var senderType = internalAccount ? SupportSenderType.Employee : SupportSenderType.Reader;
            var item = new SupportMessage
            {
                SupportTicketId = id,
                SenderAccountId = sender,
                SenderType = senderType,
                Content = r.Content.Trim()
            };
            ticket.LastMessageAt = DateTimeOffset.UtcNow;
            ticket.UnreadByReader = senderType != SupportSenderType.Reader;
            ticket.UnreadByStaff = senderType == SupportSenderType.Reader;
            db.Add(item); await db.SaveChangesAsync(ct);
            await hub.Clients.Group($"ticket:{id}").SendAsync("message", item, ct); return Results.Ok(item);
        });
        WithPermission(support.MapPost("/tickets/{id:int}/claim", async (int id, HttpContext http, LibraryDbContext db) =>
        {
            var item = await db.SupportTickets.FindAsync(id); if (item is null) return Results.NotFound();
            item.AssignedStaffAccountId = AccountId(http.User); item.Status = SupportTicketStatus.InProgress;
            await db.SaveChangesAsync(); return Results.NoContent();
        }).RequireAuthorization("InternalOnly"), PermissionCodes.SupportClaim);
        WithPermission(support.MapPost("/tickets/{id:int}/close", async (
            int id, LibraryDbContext db, CancellationToken ct) =>
        {
            var item = await db.SupportTickets.FindAsync([id], ct);
            if (item is null) return Results.NotFound();
            if (item.Status == SupportTicketStatus.Closed) return Results.NoContent();
            item.Status = SupportTicketStatus.Closed;
            item.ClosedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization("InternalOnly"), PermissionCodes.SupportClaim);
    }

    private static void MapAdministration(RouteGroupBuilder api)
    {
        var employees = api.MapGroup("/employees").RequireAuthorization("InternalOnly");
        WithPermission(employees.MapGet("/", async (LibraryDbContext db) => Results.Ok(await db.Employees.AsNoTracking()
            .Where(x => !x.IsDeleted).Include(x => x.Position).OrderBy(x => x.FullName).ToListAsync())),
            PermissionCodes.EmployeeView);
        WithPermission(employees.MapPost("/", async (Employee input, LibraryDbContext db, CancellationToken ct) =>
        {
            var position = await db.Positions.SingleOrDefaultAsync(x => x.Id == input.PositionId && !x.IsDeleted, ct);
            if (position is null) return ValidationProblem(new Dictionary<string, string[]> { ["positionId"] = ["Chức vụ không tồn tại."] });
            if (input.RoleId.HasValue && !await db.SecurityRoles.AnyAsync(x => x.Id == input.RoleId.Value && !x.IsDeleted, ct))
                return ValidationProblem(new Dictionary<string, string[]> { ["roleId"] = ["Vai trò bảo mật không tồn tại."] });
            var employee = new Employee
            {
                EmployeeCode = input.EmployeeCode,
                FullName = input.FullName,
                Email = input.Email,
                Phone = input.Phone,
                Address = input.Address,
                NationalId = input.NationalId,
                Gender = input.Gender,
                DateOfBirth = input.DateOfBirth,
                HiredOn = input.HiredOn,
                PositionId = input.PositionId,
                Salary = input.Salary,
                Status = input.Status,
                StatusOptionId = input.StatusOptionId,
                LeaveReason = input.LeaveReason,
                LeaveStartedOn = input.LeaveStartedOn,
                UnexcusedDays = input.UnexcusedDays,
                RoleId = input.RoleId,
                IsDeleted = false,
                DeletedAt = null
            };
            EmployeePolicy.Validate(employee, position, DateOnly.FromDateTime(DateTime.UtcNow));
            db.Add(employee); await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/employees/{employee.Id}", employee);
        }), PermissionCodes.EmployeeCreate);
        WithPermission(employees.MapPut("/{id:int}", async (int id, Employee value, LibraryDbContext db, CancellationToken ct) =>
        {
            var item = await db.Employees.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (item is null) return Results.NotFound();
            var position = await db.Positions.SingleOrDefaultAsync(x => x.Id == value.PositionId && !x.IsDeleted, ct);
            if (position is null) return ValidationProblem(new Dictionary<string, string[]> { ["positionId"] = ["Chức vụ không tồn tại."] });
            if (value.RoleId.HasValue && !await db.SecurityRoles.AnyAsync(x => x.Id == value.RoleId.Value && !x.IsDeleted, ct))
                return ValidationProblem(new Dictionary<string, string[]> { ["roleId"] = ["Vai trò bảo mật không tồn tại."] });
            EmployeePolicy.Validate(value, position, DateOnly.FromDateTime(DateTime.UtcNow));
            if (value.RowVersion is { Length: > 0 })
                db.Entry(item).Property(x => x.RowVersion).OriginalValue = value.RowVersion;
            item.FullName = value.FullName; item.Email = value.Email; item.Phone = value.Phone; item.Address = value.Address;
            item.NationalId = value.NationalId; item.Gender = value.Gender; item.DateOfBirth = value.DateOfBirth;
            item.HiredOn = value.HiredOn; item.PositionId = value.PositionId; item.Salary = value.Salary;
            item.Status = value.Status; item.StatusOptionId = value.StatusOptionId; item.LeaveReason = value.LeaveReason;
            item.LeaveStartedOn = value.LeaveStartedOn; item.UnexcusedDays = value.UnexcusedDays; item.RoleId = value.RoleId;
            await db.SaveChangesAsync(ct); return Results.NoContent();
        }), PermissionCodes.EmployeeEdit);
        WithPermission(employees.MapDelete("/{id:int}", async (
            int id,
            HttpContext http,
            LibraryDbContext db,
            UserManager<LibraryUser> userManager,
            CancellationToken ct) =>
        {
            var item = await db.Employees.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (item is null) return Results.NotFound();
            var linkedAccountIds = await db.StaffAccounts
                .Where(x => x.EmployeeId == id)
                .Select(x => x.UserAccountId)
                .ToListAsync(ct);
            item.IsDeleted = true;
            item.DeletedAt = DateTimeOffset.UtcNow;
            AuditHelper.Add(db, http, "Employee.Delete", "Employee", item.EmployeeCode,
                $"Vô hiệu hóa và xóa mềm nhân viên {item.FullName} ({item.EmployeeCode}).",
                new { item.EmployeeCode, item.FullName, item.Email, item.Status },
                new { IsDeleted = true });
            await db.SaveChangesAsync(ct);
            foreach (var accountId in linkedAccountIds)
            {
                var account = await userManager.FindByIdAsync(accountId.ToString());
                if (account is not null)
                {
                    account.IsActive = false;
                    await userManager.UpdateAsync(account);
                    await userManager.UpdateSecurityStampAsync(account);
                }
            }
            return Results.NoContent();
        }), PermissionCodes.EmployeeDelete);

        var readers = api.MapGroup("/readers").RequireAuthorization("InternalOnly");
        WithPermission(readers.MapGet("/", async (LibraryDbContext db) => Results.Ok(await db.Readers.AsNoTracking()
            .Where(x => !x.IsDeleted).OrderBy(x => x.FullName).Take(500).ToListAsync())),
            PermissionCodes.ReaderView);
        WithPermission(readers.MapPut("/{id:int}", async (
            int id, ReaderAdminUpdateRequest request, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var item = await db.Readers.FindAsync([id], ct);
            if (item is null || item.IsDeleted) return Results.NotFound();
            var before = new { item.FullName, item.ExpiresOn, item.MaxBorrowBooks, item.Type, item.IsVerified, item.CommentLockMode };
            if (!VietnameseValidation.IsFullName(request.FullName))
                throw new DomainRuleException("reader.name.invalid", "Họ tên độc giả không hợp lệ.");
            if (!string.IsNullOrWhiteSpace(request.Phone) && !VietnameseValidation.IsPhone(request.Phone))
                throw new DomainRuleException("reader.phone.invalid", "Số điện thoại Việt Nam không hợp lệ.");
            if (!string.IsNullOrWhiteSpace(request.IdentityNumber)
                && !VietnameseValidation.IsIdentityNumber(request.IdentityNumber))
                throw new DomainRuleException("reader.identity.invalid", "CCCD/CMND phải có 9 hoặc 12 chữ số.");
            if (request.MaxBorrowBooks is < 1 or > 100)
                throw new DomainRuleException("reader.borrow_limit.invalid", "Giới hạn mượn phải từ 1 đến 100 sách.");
            if (request.ExpiresOn < item.RegisteredOn)
                throw new DomainRuleException("reader.expiry.invalid", "Ngày hết hạn không thể trước ngày đăng ký.");
            if (request.CommentLockMode == CommentLockMode.Temporary
                && (!request.CommentBlockedUntil.HasValue || request.CommentBlockedUntil <= DateTimeOffset.UtcNow))
                throw new DomainRuleException("reader.comment_lock.invalid", "Khóa tạm thời cần thời hạn trong tương lai.");
            var profileErrors = ValidateReaderProfile(
                request.Bio,
                request.ActiveBadge,
                request.AvatarPath,
                request.CoverImagePath,
                request.BackgroundPath);
            if (profileErrors.Count > 0) return ValidationProblem(profileErrors);

            item.FullName = VietnameseValidation.Normalize(request.FullName);
            item.DateOfBirth = request.DateOfBirth;
            item.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Replace(" ", "");
            item.Address = request.Address?.Trim();
            item.IdentityNumber = request.IdentityNumber?.Trim();
            item.ExpiresOn = request.ExpiresOn;
            item.MaxBorrowBooks = request.MaxBorrowBooks;
            item.Type = request.Type;
            item.Gender = request.Gender;
            item.IsVerified = request.IsVerified;
            item.CommentLockMode = request.CommentLockMode;
            item.CommentBlockedUntil = request.CommentLockMode == CommentLockMode.Temporary
                ? request.CommentBlockedUntil
                : null;
            ApplyReaderProfile(
                item,
                request.Bio,
                request.ActiveBadge,
                request.AvatarPath,
                request.CoverImagePath,
                request.BackgroundPath);
            AuditHelper.Add(db, http, "Reader.Update", "Reader", item.ReaderCode,
                $"Cập nhật hồ sơ độc giả {item.FullName} ({item.ReaderCode}).",
                before, new { item.FullName, item.ExpiresOn, item.MaxBorrowBooks, item.Type, item.IsVerified, item.CommentLockMode });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }), PermissionCodes.ReaderEdit);
        readers.MapPost("/{id:int}/lock", async (
            int id,
            DecisionRequest? request,
            HttpContext http,
            LibraryDbContext db,
            UserManager<LibraryUser> userManager,
            CancellationToken ct) =>
        {
            var reader = await db.Readers.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (reader is null) return Results.NotFound();
            var account = await userManager.FindByIdAsync(reader.UserAccountId.ToString());
            if (account is null) return Results.NotFound();
            var reason = string.IsNullOrWhiteSpace(request?.Reason)
                ? "Quản trị viên tạm khóa tài khoản độc giả."
                : request.Reason.Trim();
            var before = new { isActive = account.IsActive };
            account.IsActive = false;
            account.LockoutEnabled = true;
            account.LockoutEnd = DateTimeOffset.MaxValue;
            await userManager.UpdateAsync(account);
            await userManager.UpdateSecurityStampAsync(account);
            AuditHelper.Add(db, http, "Reader.Lock", "Reader", reader.ReaderCode,
                $"Khóa tài khoản độc giả {reader.FullName} ({reader.ReaderCode}): {reason}",
                before, new { isActive = false, reason });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { id = reader.Id, isLocked = true });
        }).RequireAuthorization("AdministratorOnly");
        readers.MapPost("/{id:int}/unlock", async (
            int id,
            HttpContext http,
            LibraryDbContext db,
            UserManager<LibraryUser> userManager,
            CancellationToken ct) =>
        {
            var reader = await db.Readers.SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (reader is null) return Results.NotFound();
            var account = await userManager.FindByIdAsync(reader.UserAccountId.ToString());
            if (account is null) return Results.NotFound();
            var before = new { isActive = account.IsActive };
            account.IsActive = true;
            account.LockoutEnd = null;
            await userManager.ResetAccessFailedCountAsync(account);
            await userManager.UpdateAsync(account);
            AuditHelper.Add(db, http, "Reader.Unlock", "Reader", reader.ReaderCode,
                $"Mở khóa tài khoản độc giả {reader.FullName} ({reader.ReaderCode}).",
                before, new { isActive = true });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { id = reader.Id, isLocked = false });
        }).RequireAuthorization("AdministratorOnly");
        WithPermission(readers.MapPatch("/{id:int}/profile", async (int id, ProfileRequest request, LibraryDbContext db) =>
        {
            var item = await db.Readers.FindAsync(id); if (item is null || item.IsDeleted) return Results.NotFound();
            var errors = ValidateReaderProfile(
                request.Bio,
                request.ActiveBadge,
                request.AvatarPath,
                request.CoverImagePath,
                request.BackgroundPath);
            if (errors.Count > 0) return ValidationProblem(errors);
            ApplyReaderProfile(
                item,
                request.Bio,
                request.ActiveBadge,
                request.AvatarPath,
                request.CoverImagePath,
                request.BackgroundPath);
            await db.SaveChangesAsync(); return Results.NoContent();
        }), PermissionCodes.ReaderEdit);
        WithPermission(readers.MapPut("/{id:int}/featured-books", async (int id, FeaturedBooksRequest request, LibraryDbContext db, CancellationToken ct) =>
        {
            if (request.BookIds.Count > 4 || request.BookIds.Distinct().Count() != request.BookIds.Count)
                return ValidationProblem(new Dictionary<string, string[]> { ["bookIds"] = ["Chọn tối đa 4 sách, không trùng."] });
            return await db.TransactionAsync<IResult>(async txCt =>
            {
                if (!await db.Readers.AnyAsync(x => x.Id == id && !x.IsDeleted, txCt))
                    return Results.NotFound();
                var validCount = await db.Books.CountAsync(x => request.BookIds.Contains(x.Id) && !x.IsDeleted, txCt);
                if (validCount != request.BookIds.Count)
                    return ValidationProblem(new Dictionary<string, string[]> { ["bookIds"] = ["Có đầu sách không còn tồn tại."] });
                await db.ReaderFeaturedBooks.Where(x => x.ReaderId == id).ExecuteDeleteAsync(txCt);
                db.AddRange(request.BookIds.Select((bookId, index) => new ReaderFeaturedBook { ReaderId = id, BookId = bookId, DisplayOrder = index + 1 }));
                await db.SaveChangesAsync(txCt);
                return Results.NoContent();
            }, ct);
        }), PermissionCodes.ReaderEdit);

        api.MapGet("/roles", async (LibraryDbContext db) => Results.Ok(await db.SecurityRoles.AsNoTracking()
            .Where(x => !x.IsDeleted).OrderBy(x => x.Name).ToListAsync())).RequireAuthorization("AdministratorOnly");
        api.MapGet("/permissions", async (LibraryDbContext db) => Results.Ok(await db.Permissions.AsNoTracking()
            .OrderBy(x => x.GroupName).ThenBy(x => x.Code).ToListAsync())).RequireAuthorization("AdministratorOnly");
        api.MapPut("/roles/{roleId:int}/permissions", async (int roleId, PermissionAssignment request, HttpContext http, LibraryDbContext db, CancellationToken ct) =>
        {
            var distinctIds = (request.PermissionIds ?? []).Distinct().ToList();
            return await db.TransactionAsync<IResult>(async txCt =>
            {
                var role = await db.SecurityRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == roleId && !x.IsDeleted, txCt);
                if (role is null) return Results.NotFound();
                if (distinctIds.Count > 0)
                {
                    var validCount = await db.Permissions.CountAsync(x => distinctIds.Contains(x.Id), txCt);
                    if (validCount != distinctIds.Count)
                        return ValidationProblem(new Dictionary<string, string[]>
                        {
                            ["permissionIds"] = ["Có mã quyền không tồn tại trong hệ thống."]
                        });
                }
                var previousIds = await db.RolePermissions.AsNoTracking()
                    .Where(x => x.RoleId == roleId).Select(x => x.PermissionId).OrderBy(x => x).ToListAsync(txCt);
                await db.RolePermissions.Where(x => x.RoleId == roleId).ExecuteDeleteAsync(txCt);
                db.AddRange(distinctIds.Select(x => new RolePermission { RoleId = roleId, PermissionId = x, Effect = PermissionEffect.Allow }));
                AuditHelper.Add(db, http, "Rbac.RolePermissions", "Role", role.Code,
                    $"Cập nhật danh sách quyền của vai trò '{role.Name}' ({previousIds.Count} → {distinctIds.Count} quyền).",
                    new { permissionIds = previousIds }, new { permissionIds = distinctIds.OrderBy(x => x).ToList() });
                await db.SaveChangesAsync(txCt);
                return Results.NoContent();
            }, ct);
        }).RequireAuthorization("AdministratorOnly");
        api.MapPut("/employees/{employeeId:int}/permission/{permissionId:int}", async (
            int employeeId, int permissionId, PermissionOverride request, HttpContext http, LibraryDbContext db) =>
        {
            var item = await db.UserPermissions.SingleOrDefaultAsync(x => x.EmployeeId == employeeId && x.PermissionId == permissionId);
            var previousEffect = item?.Effect;
            if (item is null) db.Add(new UserPermission { EmployeeId = employeeId, PermissionId = permissionId, Effect = request.Effect });
            else item.Effect = request.Effect;
            AuditHelper.Add(db, http, "Rbac.EmployeeOverride", "Employee", employeeId,
                $"Đặt ghi đè quyền #{permissionId} cho nhân viên #{employeeId}: {request.Effect.ToVietnamese()}.",
                new { effect = previousEffect }, new { effect = request.Effect });
            await db.SaveChangesAsync(); return Results.NoContent();
        }).RequireAuthorization("AdministratorOnly");
        api.MapDelete("/employees/{employeeId:int}/permission/{permissionId:int}", async (
            int employeeId, int permissionId, HttpContext http, LibraryDbContext db) =>
        {
            await db.UserPermissions
                .Where(x => x.EmployeeId == employeeId && x.PermissionId == permissionId)
                .ExecuteDeleteAsync();
            AuditHelper.Add(db, http, "Rbac.EmployeeOverrideRemove", "Employee", employeeId,
                $"Gỡ ghi đè quyền #{permissionId} của nhân viên #{employeeId}.", null, null);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization("AdministratorOnly");

        api.MapPost("/notifications/broadcast", async (BroadcastRequest request, HttpContext http, LibraryDbContext db, IRealtimeGateway realtime, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message))
                return ValidationProblem(new Dictionary<string, string[]> { ["broadcast"] = ["Tiêu đề và nội dung thông báo là bắt buộc."] });
            if (!IsSafeUrl(request.Link))
                return ValidationProblem(new Dictionary<string, string[]> { ["link"] = ["Đường dẫn thông báo không hợp lệ."] });
            var accountIds = await db.Readers.AsNoTracking().Where(x => !x.IsDeleted).Select(x => x.UserAccountId).ToListAsync(ct);
            var group = Guid.NewGuid();
            var safeLink = NormalizeOptional(request.Link);
            var items = accountIds.Select(x => new Notification { RecipientAccountId = x, Type = NotificationType.AdminBroadcast,
                Title = request.Title.Trim(), Message = request.Message.Trim(), Link = safeLink, BroadcastGroupId = group }).ToList();
            db.AddRange(items);
            AuditHelper.Add(db, http, "Notification.Broadcast", "Notification", group.ToString("N")[..12],
                $"Phát thông báo toàn hệ thống '{request.Title.Trim()}' tới {items.Count} độc giả.",
                null, new { title = request.Title.Trim(), recipients = items.Count });
            await db.SaveChangesAsync(ct);
            foreach (var chunk in items.Chunk(100))
                await Task.WhenAll(chunk.Select(x => realtime.NotifyAccountAsync(x.RecipientAccountId, x, ct)));
            return Results.Accepted(value: new { group, recipients = items.Count });
        }).RequireAuthorization("AdministratorOnly");

        WithPermission(api.MapGet("/reports/overview", async (LibraryDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            BorrowStatus[] realizedStatuses =
            [
                BorrowStatus.Borrowing,
                BorrowStatus.Overdue,
                BorrowStatus.PendingExtension,
                BorrowStatus.Returned,
                BorrowStatus.Completed,
                BorrowStatus.LostOrDamaged
            ];
            return Results.Ok(new
            {
                books = await db.Books.CountAsync(x => !x.IsDeleted, ct),
                readers = await db.Readers.CountAsync(x => !x.IsDeleted, ct),
                borrowing = await db.BorrowSlips.CountAsync(x => x.Status == BorrowStatus.Borrowing
                    || x.Status == BorrowStatus.Overdue
                    || x.Status == BorrowStatus.PendingExtension, ct),
                overdue = await db.BorrowSlips.CountAsync(x => x.Status == BorrowStatus.Overdue
                    || ((x.Status == BorrowStatus.Borrowing || x.Status == BorrowStatus.PendingExtension)
                        && x.Details.Any(d => d.ReturnedQuantity < d.Quantity && (d.DueAt ?? x.DueAt) < now)), ct),
                topBooks = await (from d in db.BorrowDetails.AsNoTracking()
                                  join s in db.BorrowSlips.AsNoTracking() on d.BorrowSlipId equals s.Id
                                  where realizedStatuses.Contains(s.Status)
                                  group d by d.BookId into g
                                  select new { bookId = g.Key, count = g.Sum(y => y.Quantity) })
                    .OrderByDescending(x => x.count).Take(10).ToListAsync(ct),
                topReaders = await db.BorrowSlips.AsNoTracking()
                    .Where(x => realizedStatuses.Contains(x.Status))
                    .GroupBy(x => x.ReaderId).Select(x => new { readerId = x.Key, count = x.Count() })
                    .OrderByDescending(x => x.count).Take(10).ToListAsync(ct)
            });
        }).RequireAuthorization("InternalOnly"), PermissionCodes.ReportView);

        api.MapGet("/notifications", async (HttpContext http, LibraryDbContext db) =>
            Results.Ok(await db.Notifications.AsNoTracking().Where(x => x.RecipientAccountId == AccountId(http.User))
                .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync())).RequireAuthorization();
        api.MapPost("/notifications/read-all", async (HttpContext http, LibraryDbContext db) =>
        {
            var id = AccountId(http.User);
            await db.Notifications.Where(x => x.RecipientAccountId == id && !x.IsRead)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsRead, true).SetProperty(y => y.ReadAt, DateTimeOffset.UtcNow));
            return Results.NoContent();
        }).RequireAuthorization();
        api.MapPost("/notifications/{id:int}/read", async (int id, HttpContext http, LibraryDbContext db) =>
        {
            var accountId = AccountId(http.User);
            var count = await db.Notifications
                .Where(x => x.Id == id && x.RecipientAccountId == accountId && !x.IsRead)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsRead, true)
                    .SetProperty(y => y.ReadAt, DateTimeOffset.UtcNow));
            return count == 0 && !await db.Notifications.AnyAsync(
                x => x.Id == id && x.RecipientAccountId == accountId)
                ? Results.NotFound()
                : Results.NoContent();
        }).RequireAuthorization();
        api.MapPut("/settings", async (SystemSettings input, HttpContext http, LibraryDbContext db) =>
        {
            var errors = ValidateSettings(input);
            if (errors.Count > 0) return ValidationProblem(errors);
            var item = await db.SystemSettings.SingleOrDefaultAsync();
            var before = item is null ? null : new
            {
                item.MaxExtensionDays, item.MaxExtensionCount, item.LateFeePerDay,
                item.MaxBorrowBooks, item.BorrowPeriodDays, item.PickupWindowDays,
                item.EnableAutoEmailReminders, item.DueSoonReminderHours, item.OverdueReminderIntervalDays
            };
            if (item is null) { input.Id = 0; db.Add(input); } else
            {
                item.MaxExtensionDays = input.MaxExtensionDays; item.MaxExtensionCount = input.MaxExtensionCount;
                item.LateFeePerDay = input.LateFeePerDay; item.MaxBorrowBooks = input.MaxBorrowBooks;
                item.BorrowPeriodDays = input.BorrowPeriodDays; item.PickupWindowDays = input.PickupWindowDays;
                item.EnableAutoEmailReminders = input.EnableAutoEmailReminders;
                item.DueSoonReminderHours = input.DueSoonReminderHours;
                item.OverdueReminderIntervalDays = input.OverdueReminderIntervalDays;
            }
            AuditHelper.Add(db, http, "Settings.Update", "SystemSettings", "default",
                $"Cập nhật cấu hình nghiệp vụ (mượn tối đa {input.MaxBorrowBooks} cuốn / {input.BorrowPeriodDays} ngày, phạt {input.LateFeePerDay:N0}đ/ngày, email nhắc hạn: {(input.EnableAutoEmailReminders ? "Bật" : "Tắt")}).",
                before,
                new
                {
                    input.MaxExtensionDays, input.MaxExtensionCount, input.LateFeePerDay,
                    input.MaxBorrowBooks, input.BorrowPeriodDays, input.PickupWindowDays,
                    input.EnableAutoEmailReminders, input.DueSoonReminderHours, input.OverdueReminderIntervalDays
                });
            await db.SaveChangesAsync(); return Results.NoContent();
        }).RequireAuthorization("AdministratorOnly");

        api.MapPost("/admin/webhooks/simulate", async (
            SimulateWebhookRequest request,
            HttpContext http,
            VietQrWebhookService webhooks,
            CancellationToken ct) =>
        {
            var provider = request.Provider?.Trim() switch
            {
                string p when p.Equals("Casso", StringComparison.OrdinalIgnoreCase) => "Casso",
                _ => "SePay"
            };
            if (request.Amount <= 0)
            {
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["amount"] = ["Số tiền giả lập phải lớn hơn 0."]
                });
            }
            if (string.IsNullOrWhiteSpace(request.Content))
            {
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["content"] = ["Vui lòng nhập nội dung chuyển khoản giả lập (VD: THANHTOAN FN-...)."]
                });
            }

            var refCode = string.IsNullOrWhiteSpace(request.ReferenceCode)
                ? $"SIM{DateTimeOffset.UtcNow:yyMMddHHmmss}"
                : request.ReferenceCode.Trim();
            var extId = $"sim-{provider.ToLowerInvariant()}:{Guid.NewGuid():N}"[..32];

            var result = await webhooks.ProcessTransferAsync(new NormalizedBankTransfer(
                provider,
                extId,
                refCode,
                null,
                request.Amount,
                request.Content.Trim(),
                true,
                http.Connection.RemoteIpAddress?.ToString()), ct);

            return Results.Ok(new
            {
                logId = result.LogId,
                status = result.Status.ToString(),
                statusLabel = result.Status.ToVietnamese(),
                fineId = result.FineId,
                fineCode = result.FineCode,
                appliedAmount = result.AppliedAmount,
                remainingAmount = result.RemainingAmount,
                message = result.Message
            });
        }).RequireAuthorization("AdministratorOnly");

        api.MapGet("/admin/webhooks/logs", async (LibraryDbContext db, CancellationToken ct) =>
        {
            var rows = await db.PaymentWebhookLogs.AsNoTracking()
                .OrderByDescending(x => x.ProcessedAt)
                .ThenByDescending(x => x.Id)
                .Take(25)
                .Select(x => new
                {
                    x.Id,
                    x.Provider,
                    x.ExternalTransactionId,
                    x.ReferenceCode,
                    x.Amount,
                    x.TransferContent,
                    x.MatchedFineId,
                    x.MatchedFineCode,
                    status = x.Status.ToVietnamese(),
                    x.Note,
                    x.ProcessedAt
                })
                .ToListAsync(ct);
            return Results.Ok(rows);
        }).RequireAuthorization("AdministratorOnly");

        api.MapPost("/admin/reminders/run", async (
            HttpContext http,
            LibraryDbContext db,
            BorrowReminderEmailService reminders,
            CancellationToken ct) =>
        {
            var summary = await reminders.RunSweepAsync(ct);
            AuditHelper.Add(db, http, "Reminder.RunSweep", "EmailDispatchLog", "sweep",
                $"Quét gửi email nhắc hạn thủ công: {summary.DueSoonSent} sắp đến hạn, {summary.OverdueSent} quá hạn (bỏ qua trùng/tắt: {summary.SkippedDisabledOrDuplicate}, lỗi: {summary.Failed}).",
                null,
                new { summary.DueSoonSent, summary.OverdueSent, summary.SkippedDisabledOrDuplicate, summary.Failed });
            await db.SaveChangesAsync(ct);
            return Results.Ok(summary);
        }).RequireAuthorization("AdministratorOnly");

        api.MapPost("/admin/reminders/test-email", async (
            TestEmailRequest request,
            HttpContext http,
            BorrowReminderEmailService reminders,
            CancellationToken ct) =>
        {
            var email = request.RecipientEmail?.Trim();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@') || email.Length > 256)
            {
                return ValidationProblem(new Dictionary<string, string[]>
                {
                    ["recipientEmail"] = ["Vui lòng nhập địa chỉ email nhận hợp lệ."]
                });
            }
            var log = await reminders.SendTestReminderEmailAsync(
                email,
                http.User.Identity?.Name,
                ct);
            return Results.Ok(new
            {
                id = log.Id,
                recipientEmail = log.RecipientEmail,
                status = log.Status.ToVietnamese(),
                subject = log.Subject,
                sentAt = log.SentAt
            });
        }).RequireAuthorization("AdministratorOnly");

        api.MapGet("/admin/reminders/logs", async (LibraryDbContext db, CancellationToken ct) =>
        {
            var rows = await db.EmailDispatchLogs.AsNoTracking()
                .OrderByDescending(x => x.SentAt)
                .ThenByDescending(x => x.Id)
                .Take(25)
                .Select(x => new
                {
                    x.Id,
                    x.RecipientEmail,
                    x.RecipientName,
                    templateKind = x.TemplateKind.ToVietnamese(),
                    x.Subject,
                    x.BodyPreview,
                    status = x.Status.ToVietnamese(),
                    x.ErrorMessage,
                    x.SentAt
                })
                .ToListAsync(ct);
            return Results.Ok(rows);
        }).RequireAuthorization("AdministratorOnly");
    }

    private static Guid AccountId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id : throw new UnauthorizedAccessException("Tài khoản không hợp lệ.");
    private static bool IsInternal(ClaimsPrincipal user) =>
        user.IsInRole("Staff") || user.IsInRole("Administrator");
    private static async Task<int?> ReaderIdAsync(
        ClaimsPrincipal user,
        LibraryDbContext db,
        CancellationToken ct) =>
        await db.Readers.AsNoTracking()
            .Where(x => x.UserAccountId == AccountId(user) && !x.IsDeleted)
            .Select(x => (int?)x.Id)
            .SingleOrDefaultAsync(ct);
    private static RouteHandlerBuilder WithPermission(RouteHandlerBuilder builder, string permissionCode)
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            if (user.IsInRole("Administrator")) return await next(context);
            var permissions = context.HttpContext.RequestServices.GetRequiredService<IPermissionService>();
            return await permissions.HasAsync(
                AccountId(user),
                permissionCode,
                context.HttpContext.RequestAborted)
                ? await next(context)
                : Results.Forbid();
        });
        return builder;
    }
    private static RouteHandlerBuilder WithAnyPermission(
        RouteHandlerBuilder builder,
        params string[] permissionCodes)
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            if (user.IsInRole("Administrator")) return await next(context);
            var service = context.HttpContext.RequestServices.GetRequiredService<IPermissionService>();
            foreach (var code in permissionCodes)
                if (await service.HasAsync(AccountId(user), code, context.HttpContext.RequestAborted))
                    return await next(context);
            return Results.Forbid();
        });
        return builder;
    }
    private static string RequireIdempotency(HttpContext http) =>
        http.Request.Headers.TryGetValue("Idempotency-Key", out var key) && !string.IsNullOrWhiteSpace(key)
            ? key.ToString() : throw new DomainRuleException("idempotency.required", "Thiếu Idempotency-Key.");

    private static async Task<IResult> SaveUploadedImageAsync(
        IFormFile file,
        IWebHostEnvironment environment,
        string subFolder,
        string filePrefix,
        string fieldLabel,
        CancellationToken ct)
    {
        const long maxBytes = 5 * 1024 * 1024;
        if (file.Length is <= 0 or > maxBytes)
            return ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = [$"{fieldLabel} phải có dung lượng từ 1 byte đến 5 MB."]
            });
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            return ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["Chỉ chấp nhận ảnh JPEG, PNG hoặc WebP."]
            });

        await using var input = file.OpenReadStream();
        var header = new byte[Math.Min(12, (int)file.Length)];
        var read = await input.ReadAsync(header, ct);
        var valid = extension switch
        {
            ".jpg" or ".jpeg" => read >= 3 && header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff,
            ".png" => read >= 8 && header.AsSpan(0, 8).SequenceEqual(
                new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }),
            ".webp" => read >= 12
                && header.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                && header.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false
        };
        if (!valid)
            return ValidationProblem(new Dictionary<string, string[]>
            {
                ["file"] = ["Nội dung tệp không khớp định dạng ảnh đã chọn."]
            });

        var root = string.IsNullOrWhiteSpace(environment.WebRootPath)
            ? Path.Combine(environment.ContentRootPath, "wwwroot")
            : environment.WebRootPath;
        var folder = Path.Combine(root, "uploads", subFolder);
        Directory.CreateDirectory(folder);
        var safeName = $"{filePrefix}-{Guid.NewGuid():N}{extension}";
        var destination = Path.Combine(folder, safeName);
        input.Position = 0;
        await using (var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            await input.CopyToAsync(output, ct);
        return Results.Ok(new { path = $"/uploads/{subFolder}/{safeName}" });
    }

    private static IResult ValidationProblem(IDictionary<string, string[]> errors) =>
        Results.ValidationProblem(
            errors,
            title: "Dữ liệu không hợp lệ",
            type: "https://libraryhub.local/problems/validation");

    private static Dictionary<string, string[]> ValidateSettings(SystemSettings input)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.MaxExtensionDays is < 1 or > 60) errors["maxExtensionDays"] = ["Số ngày gia hạn phải từ 1 đến 60."];
        if (input.MaxExtensionCount is < 0 or > 10) errors["maxExtensionCount"] = ["Số lần gia hạn phải từ 0 đến 10."];
        if (input.LateFeePerDay is < 0 or > 10_000_000) errors["lateFeePerDay"] = ["Tiền phạt/ngày không hợp lệ."];
        if (input.MaxBorrowBooks is < 1 or > 100) errors["maxBorrowBooks"] = ["Số sách tối đa phải từ 1 đến 100."];
        if (input.BorrowPeriodDays is < 1 or > 365) errors["borrowPeriodDays"] = ["Thời hạn mượn phải từ 1 đến 365 ngày."];
        if (input.PickupWindowDays is < 1 or > 30) errors["pickupWindowDays"] = ["Thời gian đến lấy phải từ 1 đến 30 ngày."];
        if (input.DueSoonReminderHours is < 1 or > 168) errors["dueSoonReminderHours"] = ["Thời gian nhắc trước hạn phải từ 1 đến 168 giờ."];
        if (input.OverdueReminderIntervalDays is < 1 or > 30) errors["overdueReminderIntervalDays"] = ["Chu kỳ gửi lại email quá hạn phải từ 1 đến 30 ngày."];
        return errors;
    }

    private static Dictionary<string, string[]> ValidateReaderProfile(
        string? bio,
        string? activeBadge,
        string? avatarPath,
        string? coverImagePath,
        string? backgroundPath)
    {
        var errors = new Dictionary<string, string[]>();
        if (bio?.Trim().Length > 1_000)
            errors["bio"] = ["Giới thiệu không được vượt quá 1.000 ký tự."];
        if (activeBadge?.Trim().Length > 100)
            errors["activeBadge"] = ["Badge hiển thị không được vượt quá 100 ký tự."];
        if (new[] { avatarPath, coverImagePath, backgroundPath }
            .Any(path => path?.Trim().Length > 2_048 || !IsSafeUrl(path)))
            errors["images"] = ["Đường dẫn hình ảnh không hợp lệ hoặc vượt quá 2.048 ký tự (chỉ chấp nhận đường dẫn nội bộ /... hoặc http/https)."];
        return errors;
    }

    private static bool IsSafeUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var trimmed = value.Trim();
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//", StringComparison.Ordinal))
            return true;
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static void ApplyReaderProfile(
        Reader reader,
        string? bio,
        string? activeBadge,
        string? avatarPath,
        string? coverImagePath,
        string? backgroundPath)
    {
        reader.Bio = NormalizeOptional(bio);
        reader.ActiveBadge = NormalizeOptional(activeBadge);
        reader.AvatarPath = NormalizeOptional(avatarPath);
        reader.CoverImagePath = NormalizeOptional(coverImagePath);
        reader.FullPageBackgroundPath = NormalizeOptional(backgroundPath);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<IResult?> ValidateBookReferencesAsync(
        LibraryDbContext db,
        int categoryId,
        int authorId,
        int publisherId,
        int shelfId,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!await db.Categories.AnyAsync(x => x.Id == categoryId && !x.IsDeleted, ct))
            errors["categoryId"] = ["Danh mục không tồn tại."];
        if (!await db.Authors.AnyAsync(x => x.Id == authorId && !x.IsDeleted, ct))
            errors["authorId"] = ["Tác giả không tồn tại."];
        if (!await db.Publishers.AnyAsync(x => x.Id == publisherId && !x.IsDeleted, ct))
            errors["publisherId"] = ["Nhà xuất bản không tồn tại."];
        if (!await db.Shelves.AnyAsync(x => x.Id == shelfId && !x.IsDeleted, ct))
            errors["shelfId"] = ["Kệ sách không tồn tại."];
        return errors.Count > 0 ? ValidationProblem(errors) : null;
    }

    private static void MapSimpleCrud<T>(
        RouteGroupBuilder api,
        string path,
        Func<LibraryDbContext, DbSet<T>> set,
        Action<T, T> update,
        Func<LibraryDbContext, int, CancellationToken, Task<bool>>? hasActiveReferences = null) where T : SoftDeletableEntity
    {
        var group = api.MapGroup(path).RequireAuthorization("InternalOnly");
        WithPermission(group.MapGet("/", async (LibraryDbContext db, CancellationToken ct) =>
            Results.Ok(await set(db).AsNoTracking().Where(x => !x.IsDeleted).OrderBy(x => x.Id).ToListAsync(ct))),
            PermissionCodes.CatalogView);
        WithPermission(group.MapPost("/", async ([FromBody] T input, LibraryDbContext db, CancellationToken ct) =>
        {
            if (input is Category cat && !IsSafeUrl(cat.ImagePath))
                return ValidationProblem(new Dictionary<string, string[]> { ["imagePath"] = ["Đường dẫn ảnh danh mục không hợp lệ."] });
            input.Id = 0; input.IsDeleted = false; input.DeletedAt = null;
            set(db).Add(input); await db.SaveChangesAsync(ct);
            return Results.Created($"{path}/{input.Id}", input);
        }), PermissionCodes.CatalogManage);
        WithPermission(group.MapPut("/{id:int}", async (int id, [FromBody] T input, LibraryDbContext db, CancellationToken ct) =>
        {
            if (input is Category cat && !IsSafeUrl(cat.ImagePath))
                return ValidationProblem(new Dictionary<string, string[]> { ["imagePath"] = ["Đường dẫn ảnh danh mục không hợp lệ."] });
            var old = await set(db).SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (old is null) return Results.NotFound();
            update(old, input); await db.SaveChangesAsync(ct); return Results.NoContent();
        }), PermissionCodes.CatalogManage);
        WithPermission(group.MapDelete("/{id:int}", async (int id, LibraryDbContext db, CancellationToken ct) =>
        {
            var old = await set(db).SingleOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
            if (old is null) return Results.NotFound();
            if (hasActiveReferences is not null && await hasActiveReferences(db, id, ct))
                throw new DomainRuleException("catalog.in_use", "Không thể xóa mục này vì đang được sách hoặc nhân viên sử dụng.");
            old.IsDeleted = true; old.DeletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); return Results.NoContent();
        }), PermissionCodes.CatalogManage);
    }
}

public sealed record CreateBorrowRequest(IReadOnlyList<BorrowLine> Lines, string? Note);
public sealed record WalkInBorrowRequest(int ReaderId, IReadOnlyList<BorrowLine> Lines, string? Note, bool DeliverImmediately);
public sealed record DecisionRequest(string? Reason);
public sealed record ExtensionRequest(int Days, string Reason);
public sealed record ExtensionDecision(bool Approve);
public sealed record ReturnRequest(IReadOnlyList<ReturnLine> Lines);
public sealed record ReservationRequest(int BookId, string? Note);
public sealed record StatusRequest<T>(T Status);
public sealed record BookSuspensionRequest(
    BookSuspensionType Type,
    string Reason,
    DateTimeOffset? RecallDeadline);
public sealed record BookRestoreRequest(string Reason);
public sealed record CompleteMaintenanceRequest(
    int ActualTotalQuantity,
    int AvailableQuantityAfterInspection);
public sealed record PaymentRequest(decimal Amount, string TransactionCode);
public sealed record SubmitTransferRequest(decimal? Amount, string TransactionCode);
public sealed record StaffFineCollectRequest(decimal? Amount, string? TransactionCode);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
public sealed record CommentReportRequest(int? BookCommentId, int? ProfileCommentId, string Reason);
public sealed record ModerationActionRequest(bool HideComment, int? LockReaderDays, string? Resolution);
public sealed record RatingRequest(int Stars, string? Review);
public sealed record CommentRequest(int? ParentId, string Content);
public sealed record ReadingRequest(int CurrentPage, int TotalPages);
public sealed record ReaderProfileUpdateRequest(string FullName, string? Phone, string? Address, string? Bio);
public sealed record TicketRequest(string Subject, string Message);
public sealed record MessageRequest(string Content);
public sealed record ChatRequest(string Question, IReadOnlyList<ChatTurn>? History = null);
public sealed record ProfileRequest(string? Bio, string? ActiveBadge, string? AvatarPath, string? CoverImagePath, string? BackgroundPath);
public sealed record ReaderAdminUpdateRequest(
    string FullName,
    DateOnly? DateOfBirth,
    string? Phone,
    string? Address,
    string? IdentityNumber,
    DateOnly ExpiresOn,
    int MaxBorrowBooks,
    ReaderType Type,
    Gender Gender,
    bool IsVerified,
    CommentLockMode CommentLockMode,
    DateTimeOffset? CommentBlockedUntil,
    string? Bio = null,
    string? ActiveBadge = null,
    string? AvatarPath = null,
    string? CoverImagePath = null,
    string? BackgroundPath = null);
public sealed record FeaturedBooksRequest(IReadOnlyList<int> BookIds);
public sealed record PermissionAssignment(IReadOnlyList<int> PermissionIds);
public sealed record PermissionOverride(PermissionEffect Effect);
public sealed record BroadcastRequest(string Title, string Message, string? Link);
public sealed record SimulateWebhookRequest(string Provider, decimal Amount, string Content, string? ReferenceCode);
public sealed record TestEmailRequest(string RecipientEmail);
