using System.Globalization;
using AuthService.Api.Data;
using AuthService.Api.Dtos;
using AuthService.Api.Entities;
using AuthService.Api.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Common;

namespace AuthService.Api.Services;

public sealed class AuthServiceImpl(AuthDbContext db, IJwtTokenService tokenService, IAvatarStorage avatarStorage) : IAuthService
{
    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var emailTaken = await db.Users.AnyAsync(u => u.Email == normalizedEmail, ct);
        if (emailTaken)
        {
            throw new ConflictException("Email đã được đăng ký.");
        }

        // Self-registration is always Student — Teacher/Admin accounts are only created by
        // admin-service, closing the F1 privilege-escalation hole from the old Supabase RLS design.
        // CapBac/SoDienThoai/NamHoc (Việc 3.1) tùy chọn, chỉ có ý nghĩa cho Student nên nhận thẳng
        // ở đây — validator đã đảm bảo giá trị hợp lệ nếu có (không cần strip theo role như
        // UpdateProfileAsync, vì đăng ký luôn là Student).
        var user = new User
        {
            Email = normalizedEmail,
            Name = request.Name.Trim(),
            PasswordHash = PasswordHasher.Hash(request.Password),
            Role = Roles.Student,
            CapBac = NormalizeOptional(request.CapBac),
            SoDienThoai = NormalizeOptional(request.SoDienThoai),
            NamHoc = NormalizeOptional(request.NamHoc),
        };

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        return BuildAuthResponse(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalizedEmail, ct);

        if (user is null || !PasswordHasher.Verify(request.Password, user.PasswordHash))
        {
            throw new AuthenticationFailedException("Email hoặc mật khẩu không đúng.");
        }

        return BuildAuthResponse(user);
    }

    public async Task<UserResponse> GetByIdAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.");

        return ToUserResponse(user);
    }

    public async Task<IReadOnlyList<UserNameResponse>> GetNamesByIdsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        return await db.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new UserNameResponse(u.Id, u.Name, u.Role))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<UserResponse>> ListUsersAsync(string? role, Guid? lopId, Guid? khoaId, CancellationToken ct)
    {
        var query = db.Users.AsQueryable();
        if (!string.IsNullOrWhiteSpace(role))
        {
            query = query.Where(u => u.Role == role);
        }

        if (lopId is not null)
        {
            query = query.Where(u => u.LopId == lopId);
        }

        if (khoaId is not null)
        {
            // Vật chất hóa danh sách LopId thành List<Guid> thật trước khi Contains() — nested
            // IQueryable-trong-IQueryable không dịch được nhất quán trên EF Core InMemory provider
            // (dùng cho test local), dù chạy đúng trên SQL Server thật.
            var lopIdsInKhoa = await db.Lops.Where(l => l.KhoaId == khoaId).Select(l => l.Id).ToListAsync(ct);
            query = query.Where(u => u.LopId != null && lopIdsInKhoa.Contains(u.LopId!.Value));
        }

        return await query.OrderBy(u => u.Name)
            .Select(u => new UserResponse(
                u.Id, u.Email, u.Name, u.Role, u.LopId, u.ChucVu, u.AvatarUrl,
                u.CapBac, u.SoDienThoai, u.NamHoc, u.BoMonKhoa, null))
            .ToListAsync(ct);
    }

    public async Task<UserResponse> ChangeRoleAsync(Guid userId, string newRole, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.");

        user.Role = newRole;
        await db.SaveChangesAsync(ct);

        return ToUserResponse(user) with { NgaySinh = null };
    }

    public async Task<IReadOnlyList<StudentSearchResponse>> SearchStudentsByEmailAsync(string email, CancellationToken ct)
    {
        var trimmed = email.Trim();
        if (trimmed.Length < 3)
        {
            return [];
        }

        return await db.Users
            .Where(u => u.Role == Roles.Student && EF.Functions.Like(u.Email, $"%{trimmed}%"))
            .OrderBy(u => u.Email)
            .Take(10)
            .Select(u => new StudentSearchResponse(u.Id, u.Name, u.Email, u.LopId))
            .ToListAsync(ct);
    }

    public async Task<UserResponse> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.");

        var email = request.Email?.Trim().ToLowerInvariant();
        var changingEmail = email is not null && email != user.Email;
        if (changingEmail && await db.Users.AnyAsync(u => u.Id != userId && u.Email == email, ct))
        {
            throw new ConflictException("Email đã được đăng ký.");
        }

        user.Email = email ?? user.Email;
        user.Name = request.Name.Trim();
        if (request.NgaySinh is not null)
        {
            user.NgaySinh = string.IsNullOrWhiteSpace(request.NgaySinh)
                ? null
                : DateOnly.ParseExact(request.NgaySinh, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // Việc 3.1 — mỗi field chỉ áp dụng đúng role của nó, kể cả khi client gửi lên field không
        // thuộc role mình (VD Teacher gửi CapBac) — bỏ qua thay vì lỗi, đơn giản hơn cho frontend
        // (không cần lọc field trước khi gửi) mà vẫn giữ dữ liệu sạch đúng ngữ nghĩa theo role.
        if ((user.Role is Roles.Student or Roles.Teacher) && request.SoDienThoai is not null)
        {
            user.SoDienThoai = NormalizeOptional(request.SoDienThoai);
        }
        if (user.Role == Roles.Student)
        {
            if (request.CapBac is not null) user.CapBac = NormalizeOptional(request.CapBac);
            if (request.NamHoc is not null) user.NamHoc = NormalizeOptional(request.NamHoc);
        }
        else if (user.Role == Roles.Teacher && request.BoMonKhoa is not null)
        {
            user.BoMonKhoa = NormalizeOptional(request.BoMonKhoa);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (changingEmail && ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException("Email đã được đăng ký.");
        }

        return ToUserResponse(user);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async Task<UserResponse> UpdateAvatarAsync(Guid userId, Stream fileContent, string fileName, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.");

        var uploaded = await avatarStorage.UploadAsync(fileContent, fileName, ct);

        var oldPublicId = user.AvatarPublicId;
        user.AvatarUrl = uploaded.Url;
        user.AvatarPublicId = uploaded.PublicId;
        await db.SaveChangesAsync(ct);

        if (!string.IsNullOrWhiteSpace(oldPublicId))
        {
            try
            {
                await avatarStorage.DeleteAsync(oldPublicId, ct);
            }
            catch
            {
                // Best-effort — ảnh cũ mồ côi trên Cloudinary là vấn đề dọn dẹp nhỏ, không phải lỗi
                // chặn người dùng đổi avatar mới. Cùng convention với MaterialService.DeleteAsync.
            }
        }

        return ToUserResponse(user);
    }

    private AuthResponse BuildAuthResponse(User user)
    {
        var token = tokenService.IssueAccessToken(user.Id.ToString(), user.Email, user.Name, user.Role);
        return new AuthResponse(token.AccessToken, token.ExpiresAtUtc, ToUserResponse(user));
    }

    private static UserResponse ToUserResponse(User user) => new(
        user.Id, user.Email, user.Name, user.Role, user.LopId, user.ChucVu, user.AvatarUrl,
        user.CapBac, user.SoDienThoai, user.NamHoc, user.BoMonKhoa, user.NgaySinh);
}
