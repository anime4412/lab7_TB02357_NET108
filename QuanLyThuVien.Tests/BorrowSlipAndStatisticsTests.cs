using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.DAL;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using Xunit;

namespace QuanLyThuVien.Tests
{
    public class BorrowSlipAndStatisticsTests
    {
        private static LibraryDbContext CreateSeededContext()
        {
            var options = new DbContextOptionsBuilder<LibraryDbContext>()
                .UseInMemoryDatabase(databaseName: $"QuanLyThuVien_TestDb_{Guid.NewGuid()}")
                .Options;

            var context = new LibraryDbContext(options);
            context.Database.EnsureCreated();
            return context;
        }

        // TC_HD_01 (Happy Path): Tạo mới phiếu mượn hợp lệ với 2 đầu sách còn tồn kho
        [Fact]
        public void TC_HD_01_CreateBorrowSlip_ValidItems_ShouldSucceedAndDeductStock()
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            int initialStockBook1 = context.Books.Find(1)!.AvailableQuantity; // 10
            int initialStockBook3 = context.Books.Find(3)!.AvailableQuantity; // 14

            var result = dal.CreateBorrowSlip(
                readerId: 1,
                employeeId: 1,
                items: new List<(int BookId, int Quantity, decimal UnitPrice)>
                {
                    (1, 2, 40000),
                    (3, 1, 30000)
                },
                notes: "Test tạo phiếu mượn hợp lệ"
            );

            Assert.True(result.Success);
            Assert.NotNull(result.CreatedSlip);
            Assert.Equal(110000m, result.CreatedSlip!.TotalAmount);
            Assert.Equal("Borrowing", result.CreatedSlip.Status);
            Assert.Equal(initialStockBook1 - 2, context.Books.Find(1)!.AvailableQuantity);
            Assert.Equal(initialStockBook3 - 1, context.Books.Find(3)!.AvailableQuantity);
        }

        // TC_HD_02 (Happy Path): Xem chi tiết đơn hàng hiển thị đủ sách, số lượng, đơn giá, tổng tiền, nhân viên, ngày tạo
        [Fact]
        public void TC_HD_02_GetByIdWithDetails_ExistingSlip_ShouldReturnFullDetails()
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            var slip = dal.GetByIdWithDetails(1);

            Assert.NotNull(slip);
            Assert.Equal("HD0001", slip!.SlipCode);
            Assert.NotNull(slip.Employee);
            Assert.Equal("Nguyễn Quản Trị (Admin)", slip.Employee!.FullName);
            Assert.NotNull(slip.Reader);
            Assert.Equal(2, slip.BorrowDetails.Count);
            Assert.Equal(140000m, slip.TotalAmount);
            Assert.All(slip.BorrowDetails, d => Assert.NotNull(d.Book));
        }

        // TC_HD_03 (Happy Path): Cập nhật trạng thái sang Returned phải gán ActualReturnDate và hoàn lại tồn kho
        [Fact]
        public void TC_HD_03_UpdateStatus_ToReturned_ShouldRestoreBookStock()
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            int stockBeforeReturn = context.Books.Find(3)!.AvailableQuantity; // 14

            // Phiếu #4 đang Borrowing gồm Book 3 (Qty 3) & Book 4 (Qty 2)
            bool updated = dal.UpdateStatus(4, "Returned");
            var slipAfter = context.BorrowSlips.Find(4);

            Assert.True(updated);
            Assert.Equal("Returned", slipAfter!.Status);
            Assert.NotNull(slipAfter.ActualReturnDate);
            Assert.Equal(stockBeforeReturn + 3, context.Books.Find(3)!.AvailableQuantity);
        }

        // TC_HD_04 (Invalid Case): Tạo phiếu mượn vượt quá số lượng khả dụng trong kho phải từ chối
        [Fact]
        public void TC_HD_04_CreateBorrowSlip_QuantityExceedsStock_ShouldFail()
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            int available = context.Books.Find(6)!.AvailableQuantity; // 6

            var result = dal.CreateBorrowSlip(
                readerId: 1,
                employeeId: 1,
                items: new List<(int BookId, int Quantity, decimal UnitPrice)>
                {
                    (6, available + 5, 60000)
                }
            );

            Assert.False(result.Success);
            Assert.Null(result.CreatedSlip);
            Assert.Contains("không đủ số lượng", result.Message);
            Assert.Equal(available, context.Books.Find(6)!.AvailableQuantity);
        }

        // TC_HD_05 (Invalid Case): Số lượng <= 0 phải báo lỗi nghiệp vụ
        [Theory]
        [InlineData(0)]
        [InlineData(-3)]
        public void TC_HD_05_CreateBorrowSlip_ZeroOrNegativeQuantity_ShouldFail(int invalidQty)
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            var result = dal.CreateBorrowSlip(
                readerId: 1,
                employeeId: 1,
                items: new List<(int BookId, int Quantity, decimal UnitPrice)>
                {
                    (1, invalidQty, 40000)
                }
            );

            Assert.False(result.Success);
            Assert.Contains("lớn hơn 0", result.Message);
        }

        // TC_HD_06 (Invalid Case): Danh sách chi tiết rỗng hoặc không chọn độc giả hợp lệ phải từ chối
        [Fact]
        public void TC_HD_06_CreateBorrowSlip_EmptyItemsOrInvalidReader_ShouldFail()
        {
            using var context = CreateSeededContext();
            var dal = new BorrowSlipDAL(context);

            var emptyResult = dal.CreateBorrowSlip(1, 1, new List<(int, int, decimal)>());
            var invalidReaderResult = dal.CreateBorrowSlip(999, 1, new List<(int, int, decimal)> { (1, 1, 40000) });

            Assert.False(emptyResult.Success);
            Assert.False(invalidReaderResult.Success);
        }

        // TC_HD_07 (Security Case): Kiểm tra BorrowSlipsController & StatisticsController bắt buộc Policy ManagerOnly
        [Fact]
        public void TC_HD_07_ManagementControllers_MustRequireManagerOnlyPolicy()
        {
            var borrowAuth = typeof(BorrowSlipsController).GetCustomAttribute<AuthorizeAttribute>();
            var statsAuth = typeof(StatisticsController).GetCustomAttribute<AuthorizeAttribute>();

            Assert.NotNull(borrowAuth);
            Assert.Equal("ManagerOnly", borrowAuth!.Policy);

            Assert.NotNull(statsAuth);
            Assert.Equal("ManagerOnly", statsAuth!.Policy);
        }

        // TC_HD_08 (Boundary/Exception Case): Thống kê phải loại trừ hóa đơn Cancelled và trả đúng Top 5 sách
        [Fact]
        public void TC_HD_08_Statistics_ShouldExcludeCancelledSlipsAndReturnTop5Books()
        {
            using var context = CreateSeededContext();
            var borrowDal = new BorrowSlipDAL(context);
            var statsDal = new StatisticsDAL(context);

            // Hủy phiếu #6 (225,000 đ) -> doanh thu phải giảm đi đúng 225,000 đ
            decimal revenueBefore = statsDal.GetStatistics(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)).TotalRevenue;
            borrowDal.UpdateStatus(6, "Cancelled");
            var statsAfter = statsDal.GetStatistics(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));

            Assert.Equal(revenueBefore - 225000m, statsAfter.TotalRevenue);
            Assert.Equal(5, statsAfter.TotalSlips); // 6 phiếu trừ 1 phiếu Cancelled = 5
            Assert.True(statsAfter.Top5Books.Count <= 5);
            Assert.Equal("Clean Code", statsAfter.Top5Books.First().BookTitle);
        }
    }
}
