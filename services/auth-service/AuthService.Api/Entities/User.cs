using Shared.Contracts;

namespace AuthService.Api.Entities;

public sealed class User
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Email { get; set; }
    public required string Name { get; set; }
    public required string PasswordHash { get; set; }
    public string Role { get; set; } = Roles.Student;
    public Guid? LopId { get; set; }
    public string ChucVu { get; set; } = ChucVuValues.HocVien;
    public string? AvatarUrl { get; set; }
    /// <summary>Mã lưu trữ dùng để xoá ảnh cũ khi đổi ảnh đại diện.</summary>
    public string? AvatarPublicId { get; set; }

    // Việc 3.1 (2026-08-19) — mở rộng thông tin cá nhân, tất cả TÙY CHỌN (nullable), additive. Học
    // viên tự điền CapBac/SoDienThoai/NamHoc lúc đăng ký hoặc sau ở Hồ sơ cá nhân; BoMonKhoa chỉ áp
    // dụng cho Teacher. KHÔNG liên quan ChucVu (vai trò trong lớp: Lớp trưởng/phó) — giữ tách biệt.
    /// <summary>Cấp bậc quân hàm — PHẢI thuộc Shared.Contracts.CapBacValues.All nếu có giá trị (xem
    /// UpdateProfileRequestValidator/RegisterRequestValidator), không phải text tự do.</summary>
    public string? CapBac { get; set; }
    public string? SoDienThoai { get; set; }
    public DateOnly? NgaySinh { get; set; }
    /// <summary>Định dạng "YYYY-YYYY" (VD "2025-2026"), năm sau = năm trước + 1.</summary>
    public string? NamHoc { get; set; }
    /// <summary>Bộ môn/Khoa của giảng viên — text tự do (KHÔNG dùng entity Khoa đã có, entity đó
    /// là "khóa học theo năm nhập học" của HỌC VIÊN, nghĩa hoàn toàn khác dù trùng chữ "Khoa").</summary>
    public string? BoMonKhoa { get; set; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
}
