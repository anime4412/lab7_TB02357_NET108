# BÁO CÁO THỰC HÀNH LAB 7: KIỂM THỬ PHẦN MỀM (TEST PLAN, TEST CASE, BUG REPORT & XUNIT AUTOMATION)
**MÔN HỌC: DỰ ÁN .NET 1 (NET108 / SOF1022)**  
**LỚP: DỰ ÁN 1 — NHÓM THỰC HIỆN: NHÓM 5**  
**MÃ SINH VIÊN: TB02357**  
**ĐỀ TÀI: HỆ THỐNG QUẢN LÝ THƯ VIỆN ĐIỆN TỬ (LIBRARY MANAGEMENT SYSTEM)**  

---

## MỤC TIÊU BÀI THỰC HÀNH LAB 7
1. Hiểu đúng vai trò của kiểm thử phần mềm (QA/QC) trong vòng đời phát triển hệ thống ASP.NET Core MVC.
2. Phân tích yêu cầu, xác định phạm vi và rủi ro kiểm thử cho hệ thống Quản lý Thư viện Điện tử.
3. Xây dựng bản Kế hoạch kiểm thử (**Test Plan**) đầy đủ thành phần chuẩn kỹ thuật.
4. Thiết kế **8 Test Case** có cấu trúc chặt chẽ (gồm Happy Path và Invalid/Exception Case) cho chức năng **Tạo và xử lý Hóa đơn / Phiếu mượn trả**.
5. Thực thi kiểm thử thực tế (Manual + Automated xUnit `dotnet test`), ghi nhận lỗi (**Bug Report**) và mô tả vòng đời lỗi (**Bug Lifecycle**).
6. Ứng dụng AI trong phân tích phạm vi, lập Test Plan bằng Canvas và nhận diện điểm dễ phát sinh lỗi trong ASP.NET Core MVC.

---

## BÀI 1 (3 ĐIỂM): PHÂN TÍCH VÀ XÁC ĐỊNH PHẠM VI KIỂM THỬ

### 1. Xác định phạm vi kiểm thử

#### a. Các chức năng CẦN kiểm thử (In-Scope)
* **Phân hệ Đăng nhập & Phân quyền (`AccountController`, Policy)**:
  - Đăng nhập hợp lệ / sai mật khẩu / tài khoản bị khóa (`Active = false`).
  - Phân quyền `EmployeeOrManager` vs `ManagerOnly`, chặn truy cập trái phép về `/Home/AccessDenied` (403).
  - Cấp lại mật khẩu ngẫu nhiên qua Email (`ForgotPassword`).
* **Phân hệ Quản lý Sách & Thể loại (`BooksController`, `CategoriesController`)**:
  - CRUD Sách & Thể loại bằng EF Core Code First.
  - Lọc sách theo Thể loại, Tìm kiếm theo Tên / ISBN / Tác giả.
  - Upload ảnh qua `FileUtil` (kiểm tra định dạng đuôi file và dung lượng $\le 5\text{ MB}$).
* **Phân hệ Hóa đơn / Phiếu mượn trả (`BorrowSlipsController`, `BorrowSlipDAL`)**:
  - Tạo phiếu mượn mới, tự động tính tổng tiền và trừ tồn kho `AvailableQuantity`.
  - Hiển thị danh sách và xem chi tiết hóa đơn (sách, số lượng, đơn giá, tổng tiền, trạng thái, nhân viên tạo, ngày tạo).
  - Cập nhật trạng thái sang `Returned` / `Cancelled` và hoàn trả tồn kho sách.
* **Phân hệ Quản lý Nhân viên & Thống kê (`EmployeesController`, `StatisticsController`)**:
  - CRUD Nhân viên (kiểm tra trùng `EmployeeCode`, `Email`).
  - Thống kê Top 5 sách mượn nhiều nhất, Doanh thu theo khoảng thời gian, biểu đồ Chart.js.

#### b. Các chức năng KHÔNG nằm trong phạm vi kiểm thử (Out-of-Scope)
* Tích hợp cổng thanh toán trực tuyến bên thứ 3 (VNPay / MoMo Sandbox).
* Kiểm thử chịu tải lớn (Load / Stress Test $> 10{.}000$ người dùng đồng thời) và kiểm thử xâm nhập bảo mật chuyên sâu (Penetration Test).
* Gửi tin nhắn SMS qua nhà mạng hoặc hạ tầng Email Server Production thực tế (chỉ kiểm thử logic tạo mail / mô phỏng Offline).

### 2. Mục tiêu kiểm thử của đợt kiểm thử
* Xác minh 100% các luồng nghiệp vụ chính hoạt động đúng đặc tả, không sai lệch tính toán tiền cọc/thuê và số lượng tồn kho sách (`AvailableQuantity` luôn $\ge 0$).
* Đảm bảo cơ chế phân quyền Cookie & Policy hoạt động an toàn, không để lọt quyền chỉnh sửa/xóa cho vai trò Thủ thư (`Librarian`).
* Phát hiện và khắc phục sớm các lỗi logic, validation, exception trước khi bàn giao nghiệm thu dự án.

### 3. Phân tích ít nhất 3 rủi ro kiểm thử

| STT | Rủi ro kiểm thử | Tác động (Chất lượng / Tiến độ) | Biện pháp giảm thiểu |
| :--- | :--- | :--- | :--- |
| 1 | **Sai lệch tồn kho & Xung đột khóa ngoại EF Core (`Multiple Cascade Paths`)** | Tạo/xóa phiếu mượn có thể làm tồn kho bị âm hoặc văng lỗi SQL `500`. | Ràng buộc `AvailableQuantity >= Quantity` trong `BorrowSlipDAL`, dùng `DeleteBehavior.Restrict` và viết Unit Test kiểm chứng. |
| 2 | **Bỏ sót kiểm tra phân quyền (`[Authorize]`) ở Action POST** | Thủ thư hoặc người chưa đăng nhập có thể gọi trực tiếp POST `/Create`, `/Delete` bằng Postman/cURL. | Gắn `[Authorize(Policy = "ManagerOnly")]` ở cấp Class hoặc từng Action, bổ sung Reflection Test (`TC_HD_07`). |
| 3 | **Dữ liệu kiểm thử không đồng bộ / Môi trường SMTP offline** | Gây sai lệch kết quả thống kê Top 5 sách hoặc kẹt tiến độ test tính năng Quên mật khẩu. | Dùng Seed Data chuẩn `HasData`, viết Automation Test với `EF Core InMemoryDatabase` cô lập cho mỗi lần chạy. |
| 4 | **Lỗi phát sinh muộn sát hạn nộp bài** | Không đủ thời gian retest và vá lỗi triệt để. | Thực hiện kiểm thử cuốn chiếu song song ngay sau khi hoàn thành từng module (Lab 4–6). |

---

## BÀI 2 (2 ĐIỂM): KẾ HOẠCH KIỂM THỬ (TEST PLAN)

1. **Phạm vi kiểm thử**: Bao phủ 4 module trọng tâm của Hệ thống Quản lý Thư viện Điện tử (Đăng nhập/Phân quyền, Sách/Thể loại, Hóa đơn/Phiếu mượn trả, Nhân viên/Thống kê); loại trừ thanh toán bên thứ 3 và Load Test.
2. **Phương pháp tiếp cận kiểm thử**:
   - **Manual Testing (Kiểm thử thủ công)**: Áp dụng kỹ thuật kiểm thử hộp đen (Phân vùng tương đương, Phân tích giá trị biên, Đoán lỗi) trực tiếp trên giao diện trình duyệt cho các form nhập liệu, bộ lọc và biểu đồ Chart.js.
   - **Automation Testing (Kiểm thử tự động)**: Xây dựng project `QuanLyThuVien.Tests` sử dụng **xUnit + EF Core InMemoryDatabase** để tự động hóa kiểm thử logic `BorrowSlipDAL`, `StatisticsDAL` và kiểm tra `[Authorize]` Policy.
3. **Chiến lược kiểm thử**: Triển khai theo mô hình Tháp kiểm thử (Test Pyramid):
   - *Unit Test*: Kiểm tra từng hàm nghiệp vụ (`CreateBorrowSlip`, `UpdateStatus`, `GetStatistics`).
   - *Integration Test*: Kiểm tra tương tác giữa `DAL` và `LibraryDbContext` (đảm bảo tính toán tổng tiền, trừ/hoàn tồn kho và lọc doanh thu chính xác).
   - *System / UI Test*: Kiểm tra luồng đầu-cuối (End-to-End) trên trình duyệt từ Đăng nhập $\rightarrow$ Xem danh sách $\rightarrow$ Xem chi tiết $\rightarrow$ Xuất biểu đồ.
4. **Nguồn lực kiểm thử**:
   - *Nhân sự*: Sinh viên **TB02357** (Nhóm 5) đảm nhận vai trò QA/Tester thực thi kịch bản & Dev vá lỗi.
   - *Môi trường*: Windows 11, .NET 8.0 SDK, SQL Server 2022 / EF Core 8.0.11 InMemory, Trình duyệt Chrome / Edge.
   - *Công cụ*: Visual Studio 2022 / VS Code, xUnit Test Runner (`dotnet test`), Git/GitHub.
5. **Tiêu chí kết thúc kiểm thử (Exit Criteria)**:
   - Thực thi **100%** các Test Case đã thiết kế.
   - Tỷ lệ đạt (Pass Rate) $\ge 95\%$ (100% đối với Automation Test).
   - **0 lỗi** mức độ `Critical` hoặc `High` còn tồn đọng chưa được vá và retest.

---

## BÀI 3A (2 ĐIỂM): XÂY DỰNG TEST CASE CHO CHỨC NĂNG TẠO & XỬ LÝ HÓA ĐƠN / PHIẾU MƯỢN

Dưới đây là **8 Test Case** chi tiết (bao gồm cả **Happy Path** và **Invalid / Exception Case**) đã được thiết kế và cài đặt kiểm thử tự động trong [`QuanLyThuVien.Tests/BorrowSlipAndStatisticsTests.cs`](file:///D:/test/lab7_TB02357_NET108/QuanLyThuVien.Tests/BorrowSlipAndStatisticsTests.cs):

| Test Case ID | Unit to Test | Loại | Test Data | Steps to Execute | Expected Result |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`TC_HD_01`** | `BorrowSlipDAL.CreateBorrowSlip` | Happy Path | `ReaderId=1`, `EmployeeId=1`, Sách #1 (`Qty=2, Price=40.000`), Sách #3 (`Qty=1, Price=30.000`) | 1. Chọn độc giả hợp lệ.<br>2. Thêm 2 đầu sách còn tồn kho vào phiếu.<br>3. Gọi `CreateBorrowSlip`. | Tạo phiếu thành công (`Success=true`), `TotalAmount = 110.000`, `Status="Borrowing"`, `AvailableQuantity` của Sách #1 giảm 2, Sách #3 giảm 1. |
| **`TC_HD_02`** | `BorrowSlipsController.Details` / `GetByIdWithDetails` | Happy Path | `BorrowSlipId = 1` (`HD0001`, 2 chi tiết sách, tổng `140.000 đ`) | 1. Đăng nhập tài khoản Admin.<br>2. Truy cập `/BorrowSlips/Details/1`. | Hiển thị đầy đủ: Danh sách 2 sách, số lượng, đơn giá, tổng tiền `140.000 đ`, trạng thái, tên nhân viên tạo (`Nguyễn Quản Trị`), ngày tạo đơn. |
| **`TC_HD_03`** | `BorrowSlipDAL.UpdateStatus` | Happy Path | `BorrowSlipId = 4` (đang `Borrowing`, có 3 cuốn Sách #3), `newStatus="Returned"` | 1. Mở chi tiết phiếu #4.<br>2. Chọn trạng thái `Returned` và bấm Lưu. | Trạng thái đổi thành `Returned`, cập nhật `ActualReturnDate`, tồn kho Sách #3 được hoàn trả tăng thêm 3 cuốn. |
| **`TC_HD_04`** | `BorrowSlipDAL.CreateBorrowSlip` | Invalid Case | `BookId=6` (`AvailableQuantity=6`), nhập `Quantity = 11` | 1. Chọn Sách #6.<br>2. Nhập số lượng mượn `11` ($> 6$ cuốn khả dụng).<br>3. Xác nhận tạo đơn. | Từ chối tạo đơn (`Success=false`), thông báo *"không đủ số lượng"*, giữ nguyên tồn kho Sách #6 bằng `6`. |
| **`TC_HD_05`** | `BorrowSlipDAL.CreateBorrowSlip` | Invalid Case | `BookId=1`, `Quantity = 0` và `Quantity = -3` | 1. Chọn Sách #1.<br>2. Nhập số lượng `0` hoặc `-3`.<br>3. Thực thi tạo đơn. | Từ chối tạo đơn (`Success=false`), trả về thông báo lỗi *"Số lượng sách mượn phải lớn hơn 0"*. |
| **`TC_HD_06`** | `BorrowSlipDAL.CreateBorrowSlip` | Invalid Case | TH1: Danh sách sách rỗng `[]`.<br>TH2: `ReaderId = 999` không tồn tại. | 1. Bỏ trống giỏ sách hoặc chọn mã độc giả không hợp lệ.<br>2. Bấm Tạo phiếu. | Hệ thống từ chối lưu (`Success=false`), báo lỗi danh sách rỗng hoặc không tìm thấy độc giả hợp lệ. |
| **`TC_HD_07`** | `BorrowSlipsController` & `StatisticsController` | Exception / Security | Tài khoản Thủ thư `thuthu@thuvien.edu.vn` (`Role = Librarian`) | 1. Đăng nhập tài khoản Thủ thư.<br>2. Truy cập `/BorrowSlips` hoặc `/Statistics`. | Bị chặn bởi Policy `ManagerOnly`, tự động chuyển hướng sang `/Home/AccessDenied` (403). |
| **`TC_HD_08`** | `StatisticsDAL.GetStatistics` | Boundary / Exception | Phiếu #6 (`225.000 đ`) bị đổi sang `Cancelled`; lọc `01/11/2026 - 30/11/2026` | 1. Hủy phiếu #6.<br>2. Vào trang Thống kê lọc tháng 11/2026. | Phiếu `Cancelled` bị loại khỏi doanh thu (tổng doanh thu giảm đúng `225.000 đ`), số đơn hợp lệ còn 5, Top 5 sách hiển thị chính xác. |

---

## BÀI 3B (2 ĐIỂM): THỰC HIỆN KIỂM THỬ, GHI NHẬN LỖI & VÒNG ĐỜI LỖI

### 1. Kết quả thực hiện kiểm thử tự động (xUnit `dotnet test`)
Lệnh thực thi: `dotnet test D:\test\lab7_TB02357_NET108\QuanLyThuVien.slnx`  
Kết quả quan sát thực tế:
```text
Passed!  - Failed:     0, Passed:     9, Skipped:     0, Total:     9, Duration: 1 s - QuanLyThuVien.Tests.dll (net8.0)
```
*(8 phương thức Test Case, trong đó `TC_HD_05` chạy 2 bộ dữ liệu biên `0` và `-3` nên tổng cộng 9 lượt chạy đều đạt `Passed`).*

### 2. Bảng ghi nhận lỗi giả định phát hiện trong quá trình kiểm thử

| Bug ID | Mô tả lỗi | Steps to Reproduce | Actual Result | Expected Result | Severity | Trạng thái |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`BUG_01`** | Cho phép tạo phiếu mượn khi số lượng mượn vượt quá tồn kho khả dụng | 1. Chọn Sách #6 đang còn 6 cuốn.<br>2. Nhập số lượng mượn = `10`.<br>3. Nhấn Tạo phiếu mượn. | Hệ thống vẫn lưu phiếu mượn thành công và trừ `AvailableQuantity` thành `-4`. | Hệ thống phải chặn lại và báo lỗi *"Số lượng khả dụng không đủ"*. | **High** | **Closed** *(Đã vá trong `BorrowSlipDAL.CreateBorrowSlip` & Verified bằng `TC_HD_04`)* |
| **`BUG_02`** | Hóa đơn đã hủy (`Cancelled`) vẫn bị cộng vào tổng doanh thu thống kê | 1. Đổi trạng thái phiếu `HD0006` (`225.000 đ`) sang `Cancelled`.<br>2. Mở trang `/Statistics`. | Biểu đồ và KPI Tổng doanh thu vẫn cộng cả `225.000 đ` của đơn đã hủy. | Các đơn có trạng thái `Cancelled` phải bị loại khỏi truy vấn thống kê doanh thu. | **Medium** | **Closed** *(Đã vá bằng điều kiện `.Where(bs => bs.Status != "Cancelled")` & Verified bằng `TC_HD_08`)* |
| **`BUG_03`** | Chọn ngày bắt đầu lớn hơn ngày kết thúc (`FromDate > ToDate`) trả về bảng rỗng | 1. Vào `/Statistics`.<br>2. Chọn `FromDate = 25/11/2026`, `ToDate = 01/11/2026`.<br>3. Nhấn Lọc. | Trang hiển thị trống toàn bộ biểu đồ mà không tự hoán đổi hoặc thông báo cho người dùng. | Hệ thống tự động hoán đổi `start/end` hoặc cảnh báo khoảng ngày không hợp lệ. | **Low** | **Closed** *(Đã xử lý hoán đổi trong `StatisticsController`)* |

### 3. Vòng đời của lỗi (Bug Lifecycle) từ lúc phát hiện đến khi đóng lỗi
```text
[1. New] ──▶ [2. Assigned] ──▶ [3. Open / In Progress] ──▶ [4. Fixed] ──▶ [5. Pending Retest]
   │                                ▲                                              │
   │ (Không hợp lệ / Trùng lặp)     │ (Nếu kiểm thử lại vẫn lỗi: Reopened)         ▼
   ▼                                └────────────────────────────────────── [6. Verified] ──▶ [7. Closed]
[Rejected / Duplicate]
```
1. **New**: QA phát hiện lỗi khi thực thi Test Case, tạo phiếu ghi nhận lỗi kèm bằng chứng và gắn mức độ `Severity`.
2. **Assigned**: Trưởng nhóm (Team Lead) phân công lỗi cho lập trình viên phụ trách module đó xử lý.
3. **Open / In Progress**: Lập trình viên tái hiện lỗi, phân tích nguyên nhân gốc rễ (Root Cause) và viết mã sửa lỗi.
4. **Fixed**: Lập trình viên hoàn tất sửa lỗi, commit code và chuyển trạng thái sang chờ kiểm thử lại.
5. **Pending Retest**: QA chạy lại Test Case tương ứng trên bản build mới (cùng kiểm thử hồi quy - Regression Test).
6. **Verified / Reopened**: Nếu lỗi đã hết hoàn toàn $\rightarrow$ **Verified**; nếu lỗi vẫn còn hoặc phát sinh lỗi mới $\rightarrow$ **Reopened** quay lại bước 3.
7. **Closed**: Sau khi xác nhận ổn định trên bản build cuối cùng, QA đóng lỗi chính thức.

---

## BÀI 4 (1 ĐIỂM): ỨNG DỤNG AI TRONG PHÂN TÍCH VÀ XÂY DỰNG KỊCH BẢN KIỂM THỬ

### 1. Prompt phân tích và xác định phạm vi kiểm thử
```text
Vai trò: Bạn là Kỹ sư QA/QC chuyên nghiệp cho hệ thống web .NET.
Bối cảnh: Tôi đang kiểm thử Hệ thống Quản lý Thư viện Điện tử xây dựng bằng ASP.NET Core 8 MVC + EF Core Code First, gồm các module: Đăng nhập & Phân quyền Cookie/Policy, Quản lý Sách & Thể loại, Quản lý Hóa đơn/Phiếu mượn trả, Quản lý Nhân viên, và Thống kê doanh thu bằng Chart.js.
Yêu cầu: Hãy phân tích và liệt kê rõ:
1) Danh sách các chức năng In-Scope cần ưu tiên kiểm thử kỹ nhất.
2) Các phần Out-of-Scope nên loại trừ trong đợt kiểm thử hiện tại.
3) 4 rủi ro kiểm thử lớn nhất có thể ảnh hưởng tới chất lượng dữ liệu hoặc tiến độ dự án kèm giải pháp phòng ngừa.
```

### 2. Prompt lập Kế hoạch kiểm thử (Test Plan) — Sử dụng tính năng Canvas của AI
```text
Hãy mở một tài liệu trên Canvas để soạn thảo bản Kế hoạch kiểm thử (Test Plan) hoàn chỉnh cho Hệ thống Quản lý Thư viện Điện tử (.NET 8 MVC + EF Core Code First).
Cấu trúc tài liệu Canvas cần có:
- Mục 1: Phạm vi kiểm thử (In-Scope & Out-of-Scope).
- Mục 2: Phương pháp tiếp cận kết hợp Manual Testing (Hộp đen) và Automation Testing (xUnit + EF Core InMemory).
- Mục 3: Chiến lược kiểm thử theo tháp Unit -> Integration -> E2E.
- Mục 4: Bảng phân bổ nguồn lực (Nhân sự, Môi trường, Công cụ) và Lịch trình.
- Mục 5: Tiêu chí bắt đầu (Entry Criteria) và Tiêu chí kết thúc (Exit Criteria).
Xuất dưới dạng bảng biểu rõ ràng để tôi dễ dàng chỉnh sửa trực tiếp trên Canvas.
```

### 3. Prompt xác định những vị trí hay xảy ra lỗi của hệ thống ASP.NET Core MVC
```text
Dựa trên kiến trúc ASP.NET Core 8 MVC sử dụng Entity Framework Core Code First và Cookie Authentication, hãy chỉ ra các vị trí/lỗi kinh điển dễ xảy ra bug nhất trong quá trình lập trình thực tế:
1) Lỗi liên quan đến EF Core (thiếu .Include() gây NullReferenceException, xung đột Multiple Cascade Paths, quên AsNoTracking hoặc SaveChanges).
2) Lỗi bảo mật Controller (quên [Authorize(Policy)], thiếu [ValidateAntiForgeryToken], lỗ hổng Over-posting khi binding Model).
3) Lỗi xử lý Form & Upload file (thiếu enctype="multipart/form-data", không kiểm tra kích thước/đuôi file).
4) Lỗi hiển thị dữ liệu thống kê / Chart.js (lỗi timezone DateTime, lỗi serialize JSON từ ViewBag).
Hãy kèm theo cách phòng tránh nhanh cho từng vị trí.
```
