using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Api.Data;
using AuthService.Api.Dtos;
using AuthService.Api.Entities;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts;
using Shared.Infrastructure.Auth;
using Xunit;

namespace AuthService.Tests.Integration;

public sealed class CommunityEndpointsTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string Route = "/api/v1/auth/community/posts";
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task Editing_a_post_replaces_its_audience_and_keeps_invite_emails_private()
    {
        var author = await CreateMemberAsync(Roles.Teacher);
        var removed = await CreateMemberAsync(Roles.Student);
        var added = await CreateMemberAsync(Roles.Teacher);
        var post = await PostAsync(author.Token, "Selected", removed.Email, attachFile: true);
        var change = new { title = "Tiêu đề mới", text = "Nội dung đã sửa", audience = "Selected", emails = added.Email };
        using var deniedEdit = await SendAsync(HttpMethod.Put, post, removed.Token, JsonContent.Create(change));
        Assert.Equal(HttpStatusCode.NotFound, deniedEdit.StatusCode);
        using var edited = await SendAsync(HttpMethod.Put, post, author.Token, JsonContent.Create(change));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        await AssertVisibilityAsync(removed.Token, post, false);
        await AssertVisibilityAsync(added.Token, post, true);
        using var invited = await SendAsync(HttpMethod.Get, post, added.Token);
        var thread = await ReadDataAsync(invited);
        Assert.Equal(change.title, thread.GetProperty("post").GetProperty("title").GetString());
        Assert.Equal(change.text, thread.GetProperty("text").GetString());
        Assert.True(!thread.TryGetProperty("readerEmails", out var emails) || emails.ValueKind == JsonValueKind.Null);
        var file = Assert.Single(thread.GetProperty("files").EnumerateArray());
        using var deniedDownload = await SendAsync(HttpMethod.Get, $"{post}/files/{file.GetProperty("id").GetGuid()}", removed.Token);
        Assert.Equal(HttpStatusCode.NotFound, deniedDownload.StatusCode);

        using var own = await SendAsync(HttpMethod.Get, post, author.Token);
        var readers = (await ReadDataAsync(own)).GetProperty("readerEmails").EnumerateArray();
        Assert.Equal(added.Email, Assert.Single(readers).GetString());
        using var everyone = await SendAsync(HttpMethod.Put, post, author.Token, JsonContent.Create(change with { audience = "Everyone" }));
        Assert.Equal(HttpStatusCode.OK, everyone.StatusCode);
        await AssertVisibilityAsync(removed.Token, post, true);
    }

    [Fact]
    public async Task Only_comment_owner_can_edit_or_delete_it_and_deletion_removes_its_attachment()
    {
        var author = await CreateMemberAsync(Roles.Teacher);
        var commenter = await CreateMemberAsync(Roles.Student);
        var post = await PostAsync(author.Token, "Everyone");
        using var form = Form(("text", "Bình luận ban đầu"));
        form.Add(new ByteArrayContent("Tài liệu của bình luận"u8.ToArray()), "files", "gop-y.txt");
        using var posted = await SendAsync(HttpMethod.Post, post + "/comments", commenter.Token, form);
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);

        using var shown = await SendAsync(HttpMethod.Get, post, commenter.Token);
        var saved = Assert.Single((await ReadDataAsync(shown)).GetProperty("comments").GetProperty("items").EnumerateArray());
        Assert.True(saved.GetProperty("canManage").GetBoolean());
        var comment = $"{post}/comments/{saved.GetProperty("id").GetGuid()}";
        var file = Assert.Single(saved.GetProperty("files").EnumerateArray());
        var filePath = $"{post}/files/{file.GetProperty("id").GetGuid()}";
        var change = new { text = "Bình luận đã sửa" };
        using var deniedEdit = await SendAsync(HttpMethod.Put, comment, author.Token, JsonContent.Create(change));
        Assert.Equal(HttpStatusCode.NotFound, deniedEdit.StatusCode);
        using var deniedDelete = await SendAsync(HttpMethod.Delete, comment, author.Token);
        Assert.Equal(HttpStatusCode.NotFound, deniedDelete.StatusCode);

        using var edited = await SendAsync(HttpMethod.Put, comment, commenter.Token, JsonContent.Create(change));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var reloaded = await SendAsync(HttpMethod.Get, post, author.Token);
        var updated = Assert.Single((await ReadDataAsync(reloaded)).GetProperty("comments").GetProperty("items").EnumerateArray());
        Assert.Equal(change.text, updated.GetProperty("text").GetString());
        Assert.False(updated.GetProperty("canManage").GetBoolean());
        using var stillDownloadable = await SendAsync(HttpMethod.Get, filePath, author.Token);
        Assert.Equal(HttpStatusCode.OK, stillDownloadable.StatusCode);

        using var deleted = await SendAsync(HttpMethod.Delete, comment, commenter.Token);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        using var gone = await SendAsync(HttpMethod.Get, filePath, author.Token);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using var empty = await SendAsync(HttpMethod.Get, post, author.Token);
        Assert.Empty((await ReadDataAsync(empty)).GetProperty("comments").GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Only_authorized_opens_count_as_views_and_concurrent_opens_are_all_recorded()
    {
        var author = await CreateMemberAsync(Roles.Student);
        var student = await CreateMemberAsync(Roles.Student);
        var teacher = await CreateMemberAsync(Roles.Teacher);
        var post = await PostAsync(author.Token, "Students");
        using var denied = await SendAsync(HttpMethod.Get, post, teacher.Token);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var initial = await SendAsync(HttpMethod.Get, post + "?countView=false", student.Token);
        Assert.Equal(0, (await ReadDataAsync(initial)).GetProperty("post").GetProperty("viewCount").GetInt64());

        var counts = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var opened = await SendAsync(HttpMethod.Get, post, student.Token);
            return (await ReadDataAsync(opened)).GetProperty("post").GetProperty("viewCount").GetInt64();
        }));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, counts.Order());

        using var comments = await SendAsync(HttpMethod.Get, post + "?page=2&countView=false", student.Token);
        Assert.Equal(5, (await ReadDataAsync(comments)).GetProperty("post").GetProperty("viewCount").GetInt64());
        using var feed = await SendAsync(HttpMethod.Get, Route, student.Token);
        var item = (await ReadDataAsync(feed)).GetProperty("items").EnumerateArray()
            .Single(item => $"{Route}/{item.GetProperty("id").GetGuid()}" == post);
        Assert.Equal(5, item.GetProperty("viewCount").GetInt64());
    }

    [Theory]
    [InlineData("Everyone", true, true)]
    [InlineData("Students", true, false)]
    [InlineData("Teachers", false, true)]
    public async Task Audience_filters_the_feed_and_thread_but_always_allows_the_author(
        string audience, bool studentCanRead, bool teacherCanRead)
    {
        var author = await CreateMemberAsync(Roles.Teacher);
        var student = await CreateMemberAsync(Roles.Student);
        var teacher = await CreateMemberAsync(Roles.Teacher);
        var post = await PostAsync(author.Token, audience);

        await AssertVisibilityAsync(author.Token, post, true);
        await AssertVisibilityAsync(student.Token, post, studentCanRead);
        await AssertVisibilityAsync(teacher.Token, post, teacherCanRead);
        using var anonymous = await _client.GetAsync(post);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Email_invites_follow_the_account_and_protect_comments_and_attachments()
    {
        var author = await CreateMemberAsync(Roles.Student);
        var invited = await CreateMemberAsync(Roles.Teacher);
        var other = await CreateMemberAsync(Roles.Teacher);
        var post = await PostAsync(author.Token, "Selected", invited.Email.ToUpperInvariant(), attachFile: true);

        await AssertVisibilityAsync(invited.Token, post, true);
        await AssertVisibilityAsync(other.Token, post, false);

        using var changed = await SendAsync(HttpMethod.Put, "/api/v1/auth/me", invited.Token,
            JsonContent.Create(new UpdateProfileRequest("Trần Thị Hoa", Email: $"changed-{invited.Id:N}@test.local")));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var replacement = await CreateMemberAsync(Roles.Teacher, invited.Email);
        await AssertVisibilityAsync(replacement.Token, post, false);

        using var deniedComment = await SendAsync(HttpMethod.Post, $"{post}/comments", other.Token, Form(("text", "Không có quyền")));
        Assert.Equal(HttpStatusCode.NotFound, deniedComment.StatusCode);
        using var comment = Form(("text", "Góp ý về tài liệu"));
        comment.Add(new ByteArrayContent("Góp ý kèm theo"u8.ToArray()), "files", "gop-y.txt");
        using var added = await SendAsync(HttpMethod.Post, $"{post}/comments", invited.Token, comment);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);

        using var threadResponse = await SendAsync(HttpMethod.Get, post, author.Token);
        var thread = await ReadDataAsync(threadResponse);
        Assert.True(thread.GetProperty("canDelete").GetBoolean());
        var savedComment = Assert.Single(thread.GetProperty("comments").GetProperty("items").EnumerateArray());
        Assert.Equal("Trần Thị Hoa", savedComment.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal(Roles.Teacher, savedComment.GetProperty("author").GetProperty("role").GetString());
        Assert.Equal(TimeSpan.Zero, savedComment.GetProperty("createdAt").GetDateTimeOffset().Offset);

        var postFile = Assert.Single(thread.GetProperty("files").EnumerateArray());
        var commentFile = Assert.Single(savedComment.GetProperty("files").EnumerateArray());
        foreach (var file in new[] { postFile, commentFile })
        {
            var path = $"{post}/files/{file.GetProperty("id").GetGuid()}";
            using var allowed = await SendAsync(HttpMethod.Get, path, invited.Token);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            Assert.Equal("attachment", allowed.Content.Headers.ContentDisposition?.DispositionType);
            Assert.True(allowed.Headers.CacheControl?.NoStore);
            using var denied = await SendAsync(HttpMethod.Get, path, other.Token);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }

        using var otherDelete = await SendAsync(HttpMethod.Delete, post, invited.Token);
        Assert.Equal(HttpStatusCode.NotFound, otherDelete.StatusCode);
        using var ownerDelete = await SendAsync(HttpMethod.Delete, post, author.Token);
        Assert.Equal(HttpStatusCode.OK, ownerDelete.StatusCode);
        await AssertVisibilityAsync(invited.Token, post, false);
        using var afterDelete = await SendAsync(HttpMethod.Get, $"{post}/files/{commentFile.GetProperty("id").GetGuid()}", author.Token);
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
    }

    private async Task<string> PostAsync(string token, string audience, string emails = "", bool attachFile = false)
    {
        using var form = Form(("title", "Câu hỏi về văn kiện"), ("text", "Mời cùng đọc"), ("audience", audience), ("emails", emails));
        if (attachFile) form.Add(new ByteArrayContent("Tài liệu"u8.ToArray()), "files", "tai-lieu.txt");
        using var response = await SendAsync(HttpMethod.Post, Route, token, form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return $"{Route}/{(await ReadDataAsync(response)).GetProperty("id").GetGuid()}";
    }

    private async Task AssertVisibilityAsync(string token, string post, bool visible)
    {
        using var feed = await SendAsync(HttpMethod.Get, Route, token);
        var items = (await ReadDataAsync(feed)).GetProperty("items").EnumerateArray();
        Assert.Equal(visible, items.Any(item => $"{Route}/{item.GetProperty("id").GetGuid()}" == post));
        using var thread = await SendAsync(HttpMethod.Get, post, token);
        Assert.Equal(visible ? HttpStatusCode.OK : HttpStatusCode.NotFound, thread.StatusCode);
    }

    private async Task<Member> CreateMemberAsync(string role, string? email = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var user = new User
        {
            Email = email ?? $"community-{Guid.NewGuid():N}@test.local",
            Name = "Nguyễn Văn An", Role = role, PasswordHash = "unused",
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>()
            .IssueAccessToken(user.Id.ToString(), user.Email, user.Name, user.Role).AccessToken;
        return new Member(user.Id, user.Email, token);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, HttpContent? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request);
    }

    private static MultipartFormDataContent Form(params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        return form;
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private sealed record Member(Guid Id, string Email, string Token);
}
