# BÁO CÁO THỰC HÀNH LAB 7: KIỂM THỬ PHẦN MỀM CHO DỰ ÁN LIBRARYHUB.NEXT
**MÔN HỌC: DỰ ÁN .NET 1 (NET108 / SOF1022)**  
**LỚP: DỰ ÁN 1 — NHÓM THỰC HIỆN: NHÓM 5**  
**MÃ SINH VIÊN: TB02357**  
**DỰ ÁN ÁP DỤNG: LIBRARYHUB.NEXT — HỆ THỐNG QUẢN LÝ THƯ VIỆN ĐIỆN TỬ (`.NET 10` MODULAR MONOLITH)**  
**KHO MÃ NGUỒN GỐC: `https://github.com/anime4412/LibraryHub.Next.git`**

---

## MỤC TIÊU BÀI THỰC HÀNH LAB 7
1. Hiểu đúng vai trò của kiểm thử phần mềm trong vòng đời phát triển dự án thực tế **LibraryHub.Next** (ASP.NET Core 10 MVC + EF Core 10 + Minimal API `/api/v1` + SignalR).
2. Phân tích yêu cầu, xác định phạm vi và rủi ro kiểm thử sát với các module thực tế của hệ thống (`AuthController`, `AdminController`, `BorrowService`, `ReservationService`, `FineCalculator`, `PermissionService`).
3. Lập Kế hoạch kiểm thử (**Test Plan**) kết hợp Manual Testing và Automation Testing trên nền **xUnit**.
4. Thiết kế **8 Test Case** chi tiết (Happy Path & Invalid/Exception/Security Case) cho luồng **Tạo & xử lý Phiếu mượn / Hóa đơn phạt**.
5. Thực thi kiểm thử thực tế bộ **`LibraryHub.UnitTests` (`50/50 Passed`)**, ghi nhận lỗi (**Bug Report**) và mô tả **Vòng đời lỗi (Bug Lifecycle)**.
6. Ứng dụng AI trong phân tích phạm vi, lập Test Plan bằng Canvas và phát hiện điểm hay lỗi trong ASP.NET Core MVC.

---

## BÀI 1 (3 ĐIỂM): PHÂN TÍCH VÀ XÁC ĐỊNH PHẠM VI KIỂM THỬ CHO `LIBRARYHUB.NEXT`

### 1. Xác định phạm vi kiểm thử

#### a. Các chức năng CẦN kiểm thử (In-Scope)
* **Phân hệ Đăng nhập, Bảo mật & Phân quyền (`AuthController`, `PermissionService`, `ExternalAuthenticationSecurity`)**:
  - Đăng nhập (`/login`) kiểm tra trạng thái `IsActive`, xác thực `EmailConfirmed`, khóa tài khoản sau nhiều lần sai (`IsLockedOut`).
  - Kiểm tra liên kết `StaffAccount` có `EmploymentStatus == Working` khi nhân viên đăng nhập nội bộ.
  - Phân quyền Policy `"InternalOnly"` kết hợp `PermissionCodes` (đảm bảo `UserPermission` mức `Deny` ghi đè `RolePermission` mức `Allow`).
* **Phân hệ Quản lý Sách & Danh mục (`AdminController.Books`, `AdminController.Catalog`, `/api/v1/books`, `/api/v1/search/smart`)**:
  - CRUD Sách, Thể loại, Tác giả, NXB, Kệ sách; lọc theo trạng thái (`Available`, `OutOfStock`, `Maintenance`, `Discontinued`, `EmergencyRecall`).
  - Bảo vệ sách đã phát sinh dữ liệu lịch sử (`protectedBookIds`), tìm kiếm thông minh & làm mới cache (`CatalogReadCache`).
* **Phân hệ Tạo & Xử lý Phiếu mượn / Hóa đơn phạt (`BorrowService`, `ReservationService`, `FineCalculator`, `AdminController.Circulation`, `PrintSlip`, `/api/v1/borrows/*`, `/api/v1/fines/*`)**:
  - Tạo phiếu online (`CreateAsync`) & lập phiếu tại quầy (`CreateWalkInAsync`) kèm chống trùng lặp qua `IdempotencyKey`.
  - Luồng trạng thái: `PendingApproval` $\rightarrow$ Duyệt (`ApproveAsync`) $\rightarrow$ Nhận sách (`ConfirmPickupAsync` kiểm tra `PickupExpiresAt`) $\rightarrow$ Gia hạn (`RequestExtensionAsync` / `DecideExtensionAsync`) $\rightarrow$ Trả sách & Tính phạt động (`ReturnAsync` + `FineCalculator`).
  - Xem danh sách lưu thông (`/admin/circulation`), in/chi tiết phiếu (`/admin/circulation/print/{id}`) và xử lý thu phạt tiền mặt / duyệt chuyển khoản VietQR (`submit-transfer`, `approve-transfer`, `reject-transfer`, `waive`).
* **Phân hệ Nhân sự & Báo cáo (`Employees`, `Positions`, `AdminController.ExportCsv`)**:
  - Kiểm tra quy tắc lương nhân viên khớp cấu hình `Position.SalaryAmount` (`EmployeePolicy.Validate`).
  - Xuất báo cáo CSV (`books`, `readers`, `borrows`, `fines`) có chống CSV Injection.

#### b. Các chức năng KHÔNG nằm trong phạm vi kiểm thử (Out-of-Scope)
* Hạ tầng OAuth Google/Facebook và SMTP Gmail thật của bên thứ 3 ở môi trường Internet thực (chỉ kiểm thử logic tích hợp bằng giả lập trong `OAuthIntegrationTests` / `WebhookAndReminderIntegrationTests`).
* Kiểm thử chịu tải lớn (Load / Stress Test $> 10{.}000$ kết nối đồng thời) và kiểm thử xâm nhập (Penetration Test) ở tầng mạng/VPS.
* Giao dịch chuyển khoản tự động phía ngân hàng thật ngoài quy trình đối soát mã giao dịch VietQR trong hệ thống.

### 2. Mục tiêu kiểm thử của đợt kiểm thử
* Đảm bảo toàn vẹn giao dịch (Transaction Consistency) khi tạo, duyệt, nhận và trả sách trong `BorrowService`: tồn kho `AvailableQuantity` chỉ bị trừ khi sách thực sự rời kho (`ConfirmPickupAsync` hoặc `CreateWalkInAsync` giao ngay).
* Ngăn chặn triệt để tạo trùng phiếu khi người dùng nhấn đúp nhờ cơ chế `IdempotencyKey`.
* Đảm bảo công thức tính phạt trễ hạn và hư hỏng (`FineCalculator`) chính xác 100%, đồng thời bảo vệ nghiêm ngặt tất cả endpoint `/admin/*` và `/api/v1/*` khỏi truy cập trái phép hoặc thiếu header `X-LibraryHub-Request: XMLHttpRequest`.

### 3. Phân tích rủi ro kiểm thử (4 rủi ro trọng yếu)

| STT | Rủi ro kiểm thử | Ảnh hưởng đến Chất lượng / Tiến độ | Biện pháp giảm thiểu |
| :--- | :--- | :--- | :--- |
| 1 | **Sai lệch tồn kho (`AvailableQuantity`) khi xử lý song song hoặc hết hạn lấy sách** | Có thể gây âm kho, cho mượn vượt quá bản khả dụng hoặc hoàn kho sai cho phiếu chưa từng giao. | Khóa dòng dữ liệu (`FindBookForUpdateAsync`), tính số bản đã cam kết (`CountCommittedBookQuantityAsync`) và viết Unit Test bao phủ kịch bản hết hạn lấy sách. |
| 2 | **Xung đột quyền hạn (`RolePermission` vs `UserPermission`) & nhân viên đã nghỉ việc** | Nhân viên đã bị thu hồi quyền hoặc nghỉ việc vẫn truy cập được trang quản trị `/admin/*`. | Áp dụng quy tắc `Deny` thắng `Allow` trong `PermissionService`, kiểm tra `EmploymentStatus.Working` khi đăng nhập. |
| 3 | **Khác biệt giữa `EF Core InMemory` (Unit Test) và `SQL Server` (Production)** | Các lệnh raw SQL khóa dòng như `WITH (UPDLOCK, ROWLOCK)` trong `Api.cs` không chạy được trên InMemory, dễ bỏ sót lỗi SQL khi chỉ chạy Unit Test. | Tách thành 2 lớp test rõ ràng: `LibraryHub.UnitTests` (InMemory cho logic nghiệp vụ) và `LibraryHub.IntegrationTests` (LocalDB/SQL Server thật). |
| 4 | **Thiếu cấu hình User Secrets (`ConnectionStrings`, SMTP, OAuth)** | Ứng dụng dừng khởi động hoặc test tích hợp bị fail do thiếu chuỗi kết nối cục bộ. | Tài liệu hóa rõ trong `README.md`, dùng `appsettings` mẫu an toàn và tách biệt test unit không phụ thuộc secret bên ngoài. |

---

## BÀI 2 (2 ĐIỂM): KẾ HOẠCH KIỂM THỬ (TEST PLAN) CHO `LIBRARYHUB.NEXT`

1. **Phạm vi kiểm thử**: Tập trung vào các luồng nghiệp vụ trọng tâm của `LibraryHub.Next` (Xác thực/Phân quyền, Sách & Danh mục, Phiếu mượn & Tiền phạt, Nhân sự & Xuất báo cáo); loại trừ OAuth/SMTP production thật và Load Testing.
2. **Phương pháp tiếp cận kiểm thử**:
   - **Manual Testing**: Kiểm thử hộp đen trên trình duyệt đối với giao diện Razor MVC (`/login`, `/borrow-cart`, `/admin/circulation`, `/admin/circulation/print/{id}`, `/admin/books`), kiểm thử giá trị biên và phân vùng tương đương trên form nhập liệu.
   - **Automation Testing**: Sử dụng **xUnit** kết hợp **EF Core InMemory** (`tests/LibraryHub.UnitTests`: 50 test cases tự động) và **SQL LocalDB** (`tests/LibraryHub.IntegrationTests`) chạy qua lệnh `dotnet test`.
3. **Chiến lược kiểm thử**: Áp dụng mô hình Tháp kiểm thử (Test Pyramid):
   - *Unit Test (`LibraryHub.UnitTests`)*: Kiểm tra quy tắc Domain (`FineCalculator`, `EmployeePolicy`, `ReservationPolicy`, `BorrowService`, `PermissionService`).
   - *Integration Test (`LibraryHub.IntegrationTests`)*: Kiểm tra SQL Server Transaction, OAuth Security và Webhook/Email Reminder.
   - *System / UAT Test*: Kiểm tra luồng hoàn chỉnh trên Web UI trước khi bàn giao.
4. **Nguồn lực kiểm thử**:
   - *Nhân sự*: Sinh viên **TB02357** (Nhóm 5) — phụ trách thiết kế kịch bản, chạy test và đối soát kết quả.
   - *Môi trường & Công cụ*: Windows 11, **.NET 10 SDK**, EF Core 10, SQL Server LocalDB / InMemory, **xUnit**, Visual Studio 2022, Git/GitHub.
5. **Tiêu chí kết thúc kiểm thử (Exit Criteria)**:
   - Thực thi **100%** Test Case trong kế hoạch.
   - Toàn bộ bộ test tự động **`LibraryHub.UnitTests` đạt 100% Pass (`50/50`)**.
   - **0 lỗi** mức độ `Critical` hoặc `High` còn tồn đọng chưa được sửa và kiểm thử lại (Retest).

---

## BÀI 3A (2 ĐIỂM): XÂY DỰNG TEST CASE CHO CHỨC NĂNG TẠO & XỬ LÝ PHIẾU MƯỢN / HÓA ĐƠN

Dựa trên `BorrowService.cs`, `AdminController.cs` và `Api.cs` của **LibraryHub.Next**, dưới đây là **8 Test Case** chi tiết (bao gồm cả **Happy Path** và **Invalid / Exception / Security Case**):

| Test Case ID | Unit to Test | Loại | Test Data | Steps to Execute | Expected Result |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`TC_LH_01`** | `BorrowService.CreateAsync` & `ApproveAsync` & `ConfirmPickupAsync` | Happy Path | `ReaderId=1`, `BookId=1` (`Available=3`), `Qty=2`, `IdempotencyKey="borrow-001"` | 1. Gọi `CreateAsync` 2 lần liên tiếp với cùng `IdempotencyKey`.<br>2. Gọi `ApproveAsync`.<br>3. Gọi `ConfirmPickupAsync`. | Lần 1 tạo 1 phiếu (`BR...`), lần 2 trả `Replayed=true`; Duyệt xong `Available` vẫn là `3`; Giao sách xong `Available` giảm xuống `1`, trạng thái là `Borrowing`. |
| **`TC_LH_02`** | `BorrowService.CreateWalkInAsync` (`/api/v1/borrows/walk-in`) | Happy Path | `ReaderId=1`, `BookId=1` (`Available=5`), `Qty=2`, `DeliverImmediately=true` | 1. Thủ thư mở quầy `/admin/circulation`.<br>2. Chọn độc giả, chọn 2 cuốn sách, tích *Giao sách ngay*.<br>3. Bấm Lập phiếu. | Tạo phiếu trạng thái `Borrowing`, gán `DueAt = BorrowedAt + BorrowPeriodDays`, trừ `AvailableQuantity` từ `5` còn `3` và cập nhật `LastBorrowedAt`. |
| **`TC_LH_03`** | `BorrowService.ReturnAsync` & `FineCalculator.Calculate` | Happy Path | Hạn trả `01/07`, Trả thực tế `04/07 01:00`, Tình trạng `Damaged (25%)`, Giá `100.000đ`, `Qty=2`, Phạt `7.000đ/ngày` | 1. Mở phiếu đang mượn.<br>2. Chọn trả 2 cuốn bị hư hại 25%, trễ 4 ngày.<br>3. Xác nhận hoàn trả. | `FineType = LateAndDamaged`, `LateDays = 4`, Phạt trễ `56.000đ`, Phạt hỏng `50.000đ`, Tổng tiền phạt `106.000đ`, sinh bản ghi `Fine` mới. |
| **`TC_LH_04`** | `AdminController.PrintSlip` (`/admin/circulation/print/{id}`) | Happy Path | `BorrowSlipId = 1` (gồm 2 chi tiết sách + 1 khoản phạt) | 1. Đăng nhập tài khoản có quyền `BorrowApprove`.<br>2. Truy cập `/admin/circulation/print/1`. | Trang in/chi tiết hiển thị đầy đủ: Mã phiếu, Độc giả, Danh sách sách (`Title`), Số lượng, `BorrowPrice`, Tổng tiền phạt, Trạng thái, Ngày tạo (`RequestedAt`). |
| **`TC_LH_05`** | `BorrowService.CreateAsync` (Giới hạn mượn) | Invalid Case | Độc giả đang giữ `3` cuốn, `MaxBorrowBooks = 5`, yêu cầu mượn thêm `3` cuốn | 1. Chọn độc giả đã mượn 3 cuốn.<br>2. Thêm 3 cuốn mới vào giỏ.<br>3. Gửi yêu cầu mượn. | Từ chối tạo phiếu, ném `DomainRuleException` với mã lỗi `"borrow.limit"` (*"Vượt giới hạn số sách được mượn"*). |
| **`TC_LH_06`** | `BorrowService.CreateAsync` (Dữ liệu không hợp lệ / Hết hàng) | Invalid Case | TH1: `Lines = []` (rỗng).<br>TH2: `Quantity = 0`.<br>TH3: Sách trạng thái `OutOfStock` (`Available=0`). | 1. Gửi request rỗng hoặc số lượng `<= 0` hoặc sách hết bản khả dụng. | Hệ thống từ chối và ném đúng mã lỗi: `"borrow.empty"`, `"borrow.quantity.invalid"`, hoặc `"book.out_of_stock"`. |
| **`TC_LH_07`** | `BorrowService.ConfirmPickupAsync` (Quá hạn nhận sách) | Exception / Boundary | Phiếu trạng thái `ApprovedAwaitingPickup`, `PickupExpiresAt <= UtcNow`, sách có `Available = 3` | 1. Giả lập đồng hồ vượt qua `PickupExpiresAt`.<br>2. Thủ thư gọi `ConfirmPickupAsync`. | Phiếu chuyển sang `CanceledDueToTimeout`, `AvailableQuantity` giữ nguyên `3` (không bị cộng nhầm), ném mã `"borrow.pickup.expired"`. |
| **`TC_LH_08`** | `Api.MapCirculation` & `AdminController` (Bảo mật & CSRF) | Security Case | TH1: `POST /api/v1/borrows/walk-in` thiếu header `X-LibraryHub-Request: XMLHttpRequest`.<br>TH2: Tài khoản `Reader` vào `/admin/circulation`. | 1. Gửi request thiếu header bảo vệ hoặc dùng cookie Độc giả truy cập trang Admin. | Hệ thống chặn truy cập và trả về mã lỗi **`403 Forbidden`**. |

---

## BÀI 3B (2 ĐIỂM): THỰC HIỆN KIỂM THỬ, GHI NHẬN LỖI & VÒNG ĐỜI LỖI

### 1. Kết quả chạy kiểm thử tự động thực tế trên `LibraryHub.Next`
Lệnh đã chạy: `dotnet test D:\test\lab7_TB02357_NET108\LibraryHub.Next\tests\LibraryHub.UnitTests\LibraryHub.UnitTests.csproj`  
Kết quả quan sát thực tế từ hệ thống:
```text
Test run for ...\LibraryHub.UnitTests.dll (.NETCoreApp,Version=v10.0)
Passed!  - Failed:     0, Passed:    50, Skipped:     0, Total:    50, Duration: 2 s - LibraryHub.UnitTests.dll (net10.0)
```
*(Toàn bộ **50/50 Unit Test** nghiệp vụ cốt lõi của `LibraryHub.Next` bao gồm `CoreBusinessTests`, `BookLifecycleTests`, `ExternalAuthenticationSecurityTests`, `PaymentWebhookAndReminderTests` đều đạt trạng thái **Passed**).*

### 2. Ghi nhận các lỗi phát hiện & xử lý trong quá trình phát triển / kiểm thử

| Bug ID | Mô tả lỗi | Steps to Reproduce | Actual Result | Expected Result | Severity | Trạng thái |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`BUG_LH_01`** | Hủy phiếu quá hạn nhận sách (`CanceledDueToTimeout`) làm tăng sai tồn kho nếu hoàn kho nhầm | 1. Tạo & duyệt phiếu mượn (`ApprovedAwaitingPickup`).<br>2. Cho quá hạn `PickupExpiresAt`.<br>3. Gọi `ConfirmPickupAsync`. | Nếu logic hoàn lại tồn kho chạy cả cho phiếu chưa giao, `AvailableQuantity` bị cộng vượt `TotalQuantity`. | Vì duyệt phiếu chưa trừ kho, khi hủy quá hạn không được hoàn kho; giữ nguyên `AvailableQuantity`. | **High** | **Closed** *(Đã kiểm chứng bằng test `Expired_pickup_cancels_without_releasing_stock_that_was_never_decremented`)* |
| **`BUG_LH_02`** | Gửi đúp yêu cầu tạo phiếu / giao sách đặt trước gây tạo 2 phiếu mượn giống hệt nhau | 1. Nhấn đúp nút Gửi yêu cầu mượn hoặc Giao sách tại quầy trong lúc mạng chậm. | Hệ thống tạo 2 `BorrowSlip` liên tiếp và trừ tồn kho 2 lần. | Request thứ 2 có cùng `IdempotencyKey` phải trả về kết quả cũ (`Replayed = true`), chỉ sinh 1 phiếu. | **High** | **Closed** *(Đã xử lý bằng `FindBorrowByKeyAsync` + `IdempotencyKey`)* |
| **`BUG_LH_03`** | Nhân viên bị gán quyền `Deny` cá nhân vẫn thực hiện được chức năng do Role có quyền `Allow` | 1. Role `STAFF` được gán `book.edit = Allow`.<br>2. Gán riêng cho nhân viên `UserPermission: book.edit = Deny`.<br>3. Đăng nhập và vào trang sửa sách. | Hệ thống chỉ kiểm tra quyền theo Role nên vẫn cho phép nhân viên sửa sách. | Quyền `Deny` ở mức cá nhân (`UserPermission`) phải luôn ghi đè quyền `Allow` của Role. | **Medium** | **Closed** *(Đã kiểm chứng bằng test `User_permission_denial_overrides_role_allow`)* |

### 3. Vòng đời của lỗi (Bug Lifecycle)
```text
[1. New] ──▶ [2. Assigned] ──▶ [3. Open / In Progress] ──▶ [4. Fixed] ──▶ [5. Pending Retest]
   │                                ▲                                              │
   │ (Trùng lặp / Không hợp lệ)     │ (Retest thất bại: Reopened)                  ▼
   ▼                                └────────────────────────────────────── [6. Verified] ──▶ [7. Closed]
[Rejected / Duplicate]
```
1. **New**: Tester ghi nhận lỗi kèm Steps to Reproduce, ảnh chụp / log stack trace và gắn `Severity`.
2. **Assigned**: Tech Lead / Trưởng nhóm phân công cho lập trình viên phụ trách module sửa lỗi.
3. **Open / In Progress**: Lập trình viên tái hiện lỗi, điều tra nguyên nhân gốc rễ và viết mã khắc phục kèm Unit Test hồi quy.
4. **Fixed**: Lập trình viên commit bản vá lên nhánh Git và đánh dấu lỗi đã sửa.
5. **Pending Retest**: Tester pull code mới về, chạy lại Test Case bị lỗi và bộ `dotnet test` để kiểm tra hồi quy.
6. **Verified / Reopened**: Nếu đạt kỳ vọng $\rightarrow$ **Verified**; nếu lỗi vẫn tái diễn $\rightarrow$ **Reopened** trả về bước 3.
7. **Closed**: Đóng lỗi chính thức sau khi xác nhận ổn định trước khi release.

---

## BÀI 4 (1 ĐIỂM): ỨNG DỤNG AI TRONG PHÂN TÍCH VÀ XÂY DỰNG KỊCH BẢN KIỂM THỬ

### 1. Prompt phân tích và xác định phạm vi kiểm thử
```text
Vai trò: Bạn là Kỹ sư QA Senior chuyên về hệ thống .NET Modular Monolith.
Bối cảnh: Tôi cần xác định phạm vi kiểm thử cho dự án thực tế LibraryHub.Next (ASP.NET Core 10 MVC + EF Core 10 + Minimal API /api/v1 + SignalR). Hệ thống gồm các thành phần chính: AuthController (/login), AdminController (/admin/books, /admin/circulation, /admin/exports), BorrowService (tạo phiếu, duyệt, nhận, gia hạn, trả sách), ReservationService, FineCalculator và PermissionService.
Yêu cầu: Hãy phân tích rõ:
1) Danh sách chức năng In-Scope ưu tiên cao nhất.
2) Danh sách Out-of-Scope nên loại trừ trong đợt kiểm thử hiện tại.
3) 4 rủi ro kiểm thử lớn nhất liên quan đến transaction mượn-trả, phân quyền và khác biệt giữa InMemory vs SQL Server.
```

### 2. Prompt lập Kế hoạch kiểm thử (Test Plan) — Sử dụng tính năng Canvas của AI
```text
Hãy mở một tài liệu trên Canvas để soạn thảo bản Test Plan chi tiết cho dự án LibraryHub.Next (.NET 10).
Nội dung cần có:
- Phạm vi kiểm thử (dựa trên BorrowService, FineCalculator, AdminController, AuthController).
- Phương pháp tiếp cận: kết hợp Manual Testing trên giao diện Razor View và Automation Testing bằng xUnit (LibraryHub.UnitTests & LibraryHub.IntegrationTests).
- Chiến lược kiểm thử theo Test Pyramid.
- Bảng nguồn lực (Nhân sự, Môi trường .NET 10 / SQL Server / LocalDB, Công cụ).
- Tiêu chí kết thúc kiểm thử (Exit Criteria).
```

### 3. Prompt xác định những vị trí hay xảy ra lỗi của hệ thống ASP.NET Core MVC
```text
Dựa trên kiến trúc ASP.NET Core MVC + Minimal API + EF Core Code First của dự án LibraryHub.Next, hãy liệt kê các vị trí hay phát sinh lỗi nhất trong quá trình phát triển và cách kiểm thử phát hiện sớm:
1) Lỗi xử lý transaction và concurrency (trừ nhầm AvailableQuantity khi chưa giao sách, thiếu IdempotencyKey chống double-submit, lệch hành vi giữa EF Core InMemory với câu lệnh SQL Server WITH (UPDLOCK, ROWLOCK)).
2) Lỗi EF Core truy vấn (thiếu .Include() gây NullReferenceException ở View, quên lọc điều kiện soft-delete !IsDeleted).
3) Lỗi bảo mật (quên [Authorize(Policy = "InternalOnly")] hoặc WithPermission(...), thiếu kiểm tra header X-LibraryHub-Request trên API ghi, thiếu [AutoValidateAntiforgeryToken] hoặc bỏ qua kiểm tra SafeReturnUrl).
4) Lỗi xử lý thời gian & tính toán (nhầm lẫn DateTimeOffset.UtcNow và giờ địa phương khi tính ngày trễ hạn trong FineCalculator).
```
