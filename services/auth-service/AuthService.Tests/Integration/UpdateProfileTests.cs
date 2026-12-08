using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AuthService.Api.Data;
using AuthService.Api.Dtos;
using AuthService.Api.Entities;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Common;
using Xunit;

namespace AuthService.Tests.Integration;

public sealed class UpdateProfileTests : IClassFixture<AuthApiFactory>
{
    private const string Password = "P@ssw0rd123";
    private readonly AuthApiFactory _factory;
    private readonly HttpClient _client;

    public UpdateProfileTests(AuthApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Update_profile_persists_name()
    {
        var email = $"profile-{Guid.NewGuid():N}@test.local";
        var register = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "P@ssw0rd123", "Tên Cũ"));
        var auth = (await register.Content.ReadFromJsonAsync<ApiResponse<AuthResponse>>())!.Data!;

        using var updateResponse = await UpdateAsync(auth.AccessToken, new UpdateProfileRequest("Tên Mới"));

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = (await updateResponse.Content.ReadFromJsonAsync<ApiResponse<UserResponse>>())!.Data!;
        Assert.Equal("Tên Mới", updated.Name);

        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var meResponse = await _client.SendAsync(meRequest);
        var me = (await meResponse.Content.ReadFromJsonAsync<ApiResponse<UserResponse>>())!.Data!;

        Assert.Equal("Tên Mới", me.Name);
    }

    [Theory]
    [InlineData(Roles.Student)]
    [InlineData(Roles.Teacher)]
    public async Task Update_profile_persists_personal_info_and_changes_login_email(string role)
    {
        var original = await CreateUserAsync(role);
        var newEmail = $"new-{Guid.NewGuid():N}@test.local";
        var update = new UpdateProfileRequest("Tên Mới", SoDienThoai: "0987654321",
            Email: newEmail.ToUpperInvariant(), NgaySinh: "2005-08-19");

        using var response = await UpdateAsync(original.AccessToken, update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var oldLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(original.User.Email, Password));
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        using var newLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(newEmail, Password));
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
        var saved = (await newLogin.Content.ReadFromJsonAsync<ApiResponse<AuthResponse>>())!.Data!.User;
        Assert.Equal(original.User.Id, saved.Id);
        Assert.Equal(role, saved.Role);
        Assert.Equal(newEmail, saved.Email);
        Assert.Equal(update.Name, saved.Name);
        Assert.Equal(update.SoDienThoai, saved.SoDienThoai);
        Assert.Equal(new DateOnly(2005, 8, 19), saved.NgaySinh);
        Assert.Equal(original.User.CapBac, saved.CapBac);
        Assert.Equal(original.User.BoMonKhoa, saved.BoMonKhoa);

        using var clear = await UpdateAsync(original.AccessToken,
            new UpdateProfileRequest(saved.Name, SoDienThoai: "", NgaySinh: ""));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        var cleared = (await clear.Content.ReadFromJsonAsync<ApiResponse<UserResponse>>())!.Data!;
        Assert.Equal(newEmail, cleared.Email);
        Assert.Null(cleared.NgaySinh);
        Assert.Null(cleared.SoDienThoai);
    }

    [Fact]
    public async Task Update_profile_rejects_duplicate_email_without_saving_other_changes()
    {
        var original = await CreateUserAsync(Roles.Student);
        var other = await CreateUserAsync(Roles.Teacher);
        using var response = await UpdateAsync(original.AccessToken,
            new UpdateProfileRequest("Tên Mới", Email: other.User.Email.ToUpperInvariant(), NgaySinh: "2005-08-19"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        using var login = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(original.User.Email, Password));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var saved = (await login.Content.ReadFromJsonAsync<ApiResponse<AuthResponse>>())!.Data!.User;
        Assert.Equal(original.User.Name, saved.Name);
        Assert.Null(saved.NgaySinh);
    }

    [Theory]
    [InlineData("2005-02-30")]
    [InlineData("9999-01-01")]
    public async Task Update_profile_rejects_invalid_birth_dates(string birthDate)
    {
        var original = await CreateUserAsync(Roles.Student);
        using var response = await UpdateAsync(original.AccessToken, new UpdateProfileRequest(original.User.Name, NgaySinh: birthDate));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<AuthResponse> CreateUserAsync(string role)
    {
        var user = new User
        {
            Email = $"profile-{Guid.NewGuid():N}@test.local",
            Name = "Tên Cũ",
            Role = role,
            PasswordHash = PasswordHasher.Hash(Password),
            CapBac = role == Roles.Student ? CapBacValues.ThuongSi : null,
            BoMonKhoa = role == Roles.Teacher ? "Khoa Lý luận" : null,
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Users.Add(user);
        await db.SaveChangesAsync();

        using var response = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<AuthResponse>>())!.Data!;
    }

    private async Task<HttpResponseMessage> UpdateAsync(string token, UpdateProfileRequest update)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/auth/me")
        {
            Content = JsonContent.Create(update),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }
}
