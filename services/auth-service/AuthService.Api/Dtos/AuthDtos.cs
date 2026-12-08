namespace AuthService.Api.Dtos;

// Việc 3.1 (2026-08-19) — CapBac/SoDienThoai/NamHoc TÙY CHỌN, chỉ áp dụng cho Student (đăng ký
// luôn tạo Role=Student, xem AuthServiceImpl.RegisterAsync) — Teacher/Admin không có ở màn đăng ký.
public sealed record RegisterRequest(
    string Email, string Password, string Name,
    string? CapBac = null, string? SoDienThoai = null, string? NamHoc = null);

public sealed record LoginRequest(string Email, string Password);

public sealed record UserResponse(
    Guid Id, string Email, string Name, string Role, Guid? LopId, string ChucVu, string? AvatarUrl = null,
    string? CapBac = null, string? SoDienThoai = null, string? NamHoc = null, string? BoMonKhoa = null,
    DateOnly? NgaySinh = null);

public sealed record AuthResponse(string AccessToken, DateTime ExpiresAtUtc, UserResponse User);

/// <summary>Minimal display info other services (progress-service leaderboard, admin-service
/// roster) enrich cross-service data with — name only, not email/role, to keep exposure minimal.</summary>
/// <summary>Role thêm ở Việc B (2026-08-16) — progress-service's leaderboard cần lọc bỏ tài
/// khoản Teacher/Admin (bug đã xác nhận: "Giáo viên Demo" lọt vào bảng xếp hạng vì StudentProgress
/// không phân biệt role). Không phải dữ liệu nhạy cảm hơn Name — endpoint này vốn đã mở cho mọi
/// user đã đăng nhập.</summary>
public sealed record UserNameResponse(Guid Id, string Name, string Role);

public sealed record ChangeRoleRequest(string Role);

/// <summary>LopId (gán lớp) và ChucVu (lớp trưởng/học viên) do Admin/GV chủ nhiệm sửa qua endpoint
/// riêng (Bước B), không phải self-service. CapBac/SoDienThoai/NamHoc/BoMonKhoa (Việc 3.1) LÀ self-
/// service nhưng áp dụng theo Role — service chỉ ghi field đúng vai trò (VD Teacher gửi CapBac sẽ
/// bị bỏ qua, không lỗi) — xem AuthServiceImpl.UpdateProfileAsync.</summary>
public sealed record UpdateProfileRequest(
    string Name, string? CapBac = null, string? SoDienThoai = null, string? NamHoc = null, string? BoMonKhoa = null,
    string? Email = null, string? NgaySinh = null);

/// <summary>Gap 2 mục 2 (Hướng B) — kết quả tìm học viên theo email để GV chủ nhiệm gán vào lớp
/// mình. CHỈ trả tối thiểu cần thiết cho việc đó: không có Role, ChucVu, hay bất kỳ field nào khác
/// của User — LopId hiện tại (nullable) chỉ để hiện rõ "học viên đang ở lớp khác" trước khi gán,
/// tránh gán nhầm, không phải để lộ thêm thông tin.</summary>
public sealed record StudentSearchResponse(Guid Id, string Name, string Email, Guid? LopId);
