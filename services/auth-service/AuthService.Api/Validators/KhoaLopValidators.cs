using AuthService.Api.Dtos;
using AuthService.Api.Entities;
using FluentValidation;
using Shared.Contracts;

namespace AuthService.Api.Validators;

public sealed class CreateKhoaRequestValidator : AbstractValidator<CreateKhoaRequest>
{
    public CreateKhoaRequestValidator()
    {
        RuleFor(x => x.Ten).NotEmpty().MaximumLength(128);
    }
}

public sealed class UpdateKhoaRequestValidator : AbstractValidator<UpdateKhoaRequest>
{
    public UpdateKhoaRequestValidator()
    {
        RuleFor(x => x.Ten).NotEmpty().MaximumLength(128);
    }
}

public sealed class CreateLopRequestValidator : AbstractValidator<CreateLopRequest>
{
    public CreateLopRequestValidator()
    {
        RuleFor(x => x.Ten).NotEmpty().MaximumLength(128);
        RuleFor(x => x.KhoaId).NotEmpty();
        RuleFor(x => x.NamHoc).MaximumLength(32);
    }
}

public sealed class UpdateLopRequestValidator : AbstractValidator<UpdateLopRequest>
{
    public UpdateLopRequestValidator()
    {
        RuleFor(x => x.Ten).NotEmpty().MaximumLength(128);
        RuleFor(x => x.NamHoc).MaximumLength(32);
    }
}

// AssignLopRequest/AssignGiaoVienRequest không có ràng buộc định dạng nào ngoài Guid hợp lệ (đã
// được JSON deserialization đảm bảo) — validator rỗng chỉ để thỏa mãn AddValidatorsFromAssembly/
// ValidationEndpointFilter<T> (yêu cầu IValidator<T> đăng ký trong DI), theo đúng quy ước "mỗi
// request DTO có 1 Validator tương ứng" của dự án.
public sealed class AssignLopRequestValidator : AbstractValidator<AssignLopRequest>;

public sealed class AssignGiaoVienRequestValidator : AbstractValidator<AssignGiaoVienRequest>;

public sealed class ChangeChucVuRequestValidator : AbstractValidator<ChangeChucVuRequest>
{
    public ChangeChucVuRequestValidator()
    {
        RuleFor(x => x.ChucVu).Must(cv => ChucVuValues.All.Contains(cv))
            .WithMessage($"Chức vụ phải là một trong: {string.Join(", ", ChucVuValues.All)}.");
    }
}

public sealed class ChangeCapBacRequestValidator : AbstractValidator<ChangeCapBacRequest>
{
    public ChangeCapBacRequestValidator()
    {
        RuleFor(x => x.CapBac).Must(cb => CapBacValues.All.Contains(cb)).When(x => !string.IsNullOrWhiteSpace(x.CapBac))
            .WithMessage($"Cấp bậc phải thuộc danh sách hợp lệ: {string.Join(", ", CapBacValues.All)}.");
    }
}
