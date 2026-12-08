using System.Globalization;
using System.Text.RegularExpressions;
using AuthService.Api.Dtos;
using FluentValidation;
using Shared.Contracts;

namespace AuthService.Api.Validators;

/// <summary>Việc 3.1 (2026-08-19) — quy tắc dùng chung cho CapBac/SoDienThoai/NamHoc (TÙY CHỌN, mọi
/// rule chỉ áp dụng khi có giá trị — bỏ trống luôn hợp lệ). Cả RegisterRequestValidator lẫn
/// UpdateProfileRequestValidator đều cần đúng 3 rule này, tách ra đây để không lặp logic
/// BeValidNamHoc 2 lần.</summary>
internal static class OptionalPersonalFieldRules
{
    public static bool BeValidNamHoc(string? namHoc)
    {
        if (string.IsNullOrWhiteSpace(namHoc)) return true;
        var match = Regex.Match(namHoc, @"^(\d{4})-(\d{4})$");
        return match.Success && int.Parse(match.Groups[2].Value) == int.Parse(match.Groups[1].Value) + 1;
    }
}

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(256);

        RuleFor(x => x.CapBac).Must(cb => CapBacValues.All.Contains(cb)).When(x => !string.IsNullOrWhiteSpace(x.CapBac))
            .WithMessage($"Cấp bậc phải thuộc danh sách hợp lệ: {string.Join(", ", CapBacValues.All)}.");
        RuleFor(x => x.SoDienThoai).Matches(@"^0\d{9}$").When(x => !string.IsNullOrWhiteSpace(x.SoDienThoai))
            .WithMessage("Số điện thoại phải gồm đúng 10 số, bắt đầu bằng 0.");
        RuleFor(x => x.NamHoc).Must(OptionalPersonalFieldRules.BeValidNamHoc).When(x => !string.IsNullOrWhiteSpace(x.NamHoc))
            .WithMessage("Năm học phải đúng định dạng YYYY-YYYY, năm sau = năm trước + 1 (VD 2025-2026).");
    }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class ChangeRoleRequestValidator : AbstractValidator<ChangeRoleRequest>
{
    public ChangeRoleRequestValidator()
    {
        RuleFor(x => x.Role).Must(role => Roles.All.Contains(role))
            .WithMessage($"Role phải là một trong: {string.Join(", ", Roles.All)}.");
    }
}

public sealed class UpdateProfileRequestValidator : AbstractValidator<UpdateProfileRequest>
{
    public UpdateProfileRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Hãy nhập họ và tên.")
            .MaximumLength(256).WithMessage("Họ và tên không được vượt quá 256 ký tự.");
        RuleFor(x => x.Email).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Hãy nhập email.")
            .Matches(@"^[^\s@]+@[^\s@]+$").WithMessage("Email không hợp lệ.")
            .MaximumLength(256).WithMessage("Email không được vượt quá 256 ký tự.")
            .When(x => x.Email is not null);
        RuleFor(x => x.NgaySinh).Must(date => string.IsNullOrWhiteSpace(date) ||
            (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthDate) &&
             birthDate <= DateOnly.FromDateTime(DateTime.UtcNow)))
            .WithMessage("Ngày sinh không hợp lệ hoặc nằm trong tương lai.");

        RuleFor(x => x.CapBac).Must(cb => CapBacValues.All.Contains(cb)).When(x => !string.IsNullOrWhiteSpace(x.CapBac))
            .WithMessage($"Cấp bậc phải thuộc danh sách hợp lệ: {string.Join(", ", CapBacValues.All)}.");
        RuleFor(x => x.SoDienThoai).Matches(@"^0\d{9}$").When(x => !string.IsNullOrWhiteSpace(x.SoDienThoai))
            .WithMessage("Số điện thoại phải gồm đúng 10 số, bắt đầu bằng 0.");
        RuleFor(x => x.NamHoc).Must(OptionalPersonalFieldRules.BeValidNamHoc).When(x => !string.IsNullOrWhiteSpace(x.NamHoc))
            .WithMessage("Năm học phải đúng định dạng YYYY-YYYY, năm sau = năm trước + 1 (VD 2025-2026).");
        RuleFor(x => x.BoMonKhoa).MaximumLength(200);
    }
}
