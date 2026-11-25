using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.DAL
{
    /// <summary>
    /// Quản lý Tạo mới, Xem chi tiết & Xử lý trạng thái Hóa đơn / Phiếu mượn trả (Lab 7 Testable Business Logic)
    /// </summary>
    public class BorrowSlipDAL
    {
        private readonly LibraryDbContext _context;

        public BorrowSlipDAL(LibraryDbContext context)
        {
            _context = context;
        }

        public List<BorrowSlip> GetAll()
        {
            return _context.BorrowSlips
                .Include(bs => bs.Reader)
                .Include(bs => bs.Employee)
                .Include(bs => bs.BorrowDetails)
                .OrderByDescending(bs => bs.BorrowDate)
                .AsNoTracking()
                .ToList();
        }

        public BorrowSlip? GetByIdWithDetails(int id)
        {
            return _context.BorrowSlips
                .Include(bs => bs.Reader)
                .Include(bs => bs.Employee)
                .Include(bs => bs.BorrowDetails)
                    .ThenInclude(bd => bd.Book)
                        .ThenInclude(b => b!.Category)
                .AsNoTracking()
                .FirstOrDefault(bs => bs.Id == id);
        }

        /// <summary>
        /// Tạo mới hóa đơn / phiếu mượn kèm kiểm tra nghiệp vụ chặt chẽ
        /// </summary>
        public (bool Success, string Message, BorrowSlip? CreatedSlip) CreateBorrowSlip(
            int readerId,
            int employeeId,
            List<(int BookId, int Quantity, decimal UnitPrice)> items,
            string? notes = null)
        {
            if (items == null || items.Count == 0)
            {
                return (false, "Danh sách sách mượn không được rỗng.", null);
            }

            var reader = _context.Readers.FirstOrDefault(r => r.Id == readerId && r.Active);
            if (reader == null)
            {
                return (false, "Không tìm thấy độc giả hợp lệ hoặc thẻ đã bị khóa.", null);
            }

            var details = new List<BorrowDetail>();
            decimal totalAmount = 0;

            foreach (var item in items)
            {
                if (item.Quantity <= 0)
                {
                    return (false, "Số lượng sách mượn phải lớn hơn 0.", null);
                }

                if (item.UnitPrice < 0)
                {
                    return (false, "Đơn giá không được âm.", null);
                }

                var book = _context.Books.FirstOrDefault(b => b.Id == item.BookId && b.Active);
                if (book == null)
                {
                    return (false, $"Không tìm thấy đầu sách ID #{item.BookId}.", null);
                }

                if (book.AvailableQuantity < item.Quantity)
                {
                    return (false, $"Sách \"{book.Title}\" chỉ còn {book.AvailableQuantity} cuốn khả dụng, không đủ số lượng {item.Quantity}.", null);
                }

                book.AvailableQuantity -= item.Quantity;
                totalAmount += item.Quantity * item.UnitPrice;

                details.Add(new BorrowDetail
                {
                    BookId = item.BookId,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice
                });
            }

            var slip = new BorrowSlip
            {
                SlipCode = $"HD{DateTime.Now:HHmmss}{new Random().Next(10, 99)}",
                ReaderId = readerId,
                EmployeeId = employeeId,
                BorrowDate = DateTime.Now,
                DueDate = DateTime.Now.AddDays(14),
                TotalAmount = totalAmount,
                Status = "Borrowing",
                Notes = notes,
                BorrowDetails = details
            };

            _context.BorrowSlips.Add(slip);
            _context.SaveChanges();

            return (true, "Tạo hóa đơn / phiếu mượn thành công.", slip);
        }

        public bool UpdateStatus(int id, string newStatus)
        {
            var slip = _context.BorrowSlips
                .Include(bs => bs.BorrowDetails)
                .FirstOrDefault(bs => bs.Id == id);
            if (slip == null) return false;

            string oldStatus = slip.Status;
            slip.Status = newStatus;

            // Hoàn trả tồn kho sách khi chuyển từ Đang mượn sang Đã trả hoặc Hủy đơn
            if ((newStatus == "Returned" || newStatus == "Cancelled") && oldStatus != "Returned" && oldStatus != "Cancelled")
            {
                if (newStatus == "Returned" && slip.ActualReturnDate == null)
                {
                    slip.ActualReturnDate = DateTime.Now;
                }

                foreach (var detail in slip.BorrowDetails)
                {
                    var book = _context.Books.Find(detail.BookId);
                    if (book != null)
                    {
                        book.AvailableQuantity = Math.Min(book.Quantity, book.AvailableQuantity + detail.Quantity);
                    }
                }
            }

            return _context.SaveChanges() > 0;
        }
    }
}
