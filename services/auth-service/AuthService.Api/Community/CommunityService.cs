using FluentValidation;
using FluentValidation.Results;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using AuthService.Api.Data;
using Shared.Contracts;
using Shared.Infrastructure.Common;

namespace AuthService.Api.Community;

internal sealed record CommunityAuthor(string Name, string Role);
internal sealed record CommunityFile(Guid Id, string FileName, string ContentType);
internal sealed record CommunityPostSummary(Guid Id, string Title, string Audience, CommunityAuthor Author,
    DateTimeOffset CreatedAt, int CommentCount, long ViewCount);
internal sealed record CommunityCommentView(Guid Id, CommunityAuthor Author, string Text, DateTimeOffset CreatedAt,
    List<CommunityFile> Files, bool CanManage);
internal sealed record CommunityPage<T>(T[] Items, bool HasMore);
internal sealed record CommunityThread(CommunityPostSummary Post, string Text, bool CanDelete,
    List<CommunityFile> Files, CommunityPage<CommunityCommentView> Comments, string[]? ReaderEmails);
internal sealed record CommunityPostUpdate(string? Title, string? Text, string? Audience, string? Emails);
internal sealed record CommunityCommentUpdate(string? Text);

internal sealed class CommunityService(AuthDbContext db)
{
    private const int PageSize = 20;

    public async Task<CommunityPage<CommunityPostSummary>> ListAsync(Guid userId, int page, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        var posts = await VisiblePosts(viewer)
            .OrderByDescending(post => post.CreatedAt).ThenByDescending(post => post.Id)
            .Skip(PageOffset(page)).Take(PageSize + 1)
            .Select(post => new CommunityPostSummary(post.Id, post.Title, post.Audience.ToString(),
                new CommunityAuthor(post.AuthorName, post.AuthorRole), post.CreatedAt, post.Comments.Count, post.ViewCount))
            .ToListAsync(ct);

        return ToPage(posts);
    }

    public async Task<CommunityThread> GetThreadAsync(Guid userId, Guid postId, int page, bool countView, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        var posts = VisiblePosts(viewer).Where(post => post.Id == postId);
        var header = await posts
            .Select(post => new
            {
                Post = new CommunityPostSummary(post.Id, post.Title, post.Audience.ToString(),
                    new CommunityAuthor(post.AuthorName, post.AuthorRole), post.CreatedAt, post.Comments.Count, post.ViewCount),
                post.Text,
                CanDelete = post.AuthorId == viewer.Id,
                Files = post.Attachments.Where(file => file.CommentId == null).OrderBy(file => file.FileName)
                    .Select(file => new CommunityFile(file.Id, file.FileName, file.ContentType)).ToList(),
            }).SingleOrDefaultAsync(ct) ?? throw PostNotFound();

        var comments = await posts.SelectMany(post => post.Comments)
            .OrderByDescending(comment => comment.CreatedAt).ThenByDescending(comment => comment.Id)
            .Skip(PageOffset(page)).Take(PageSize + 1)
            .Select(comment => new CommunityCommentView(comment.Id, new CommunityAuthor(comment.AuthorName, comment.AuthorRole),
                comment.Text, comment.CreatedAt, comment.Attachments.OrderBy(file => file.FileName)
                    .Select(file => new CommunityFile(file.Id, file.FileName, file.ContentType)).ToList(), comment.AuthorId == viewer.Id))
            .ToListAsync(ct);

        var readerEmails = header.CanDelete && header.Post.Audience == nameof(CommunityAudience.Selected)
            ? await db.Users.Where(user => posts.SelectMany(post => post.Readers).Any(reader => reader.UserId == user.Id))
                .OrderBy(user => user.Email).Select(user => user.Email).ToArrayAsync(ct)
            : null;

        var summary = header.Post;
        if (countView)
        {
            var viewed = await SavePostChangeAsync(posts, post => post.ViewCount++, ct);
            summary = summary with { ViewCount = viewed.ViewCount };
        }
        return new CommunityThread(summary, header.Text, header.CanDelete, header.Files, ToPage(comments), readerEmails);
    }

    public async Task<Guid> CreatePostAsync(Guid userId, IFormCollection form, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        var title = ReadTitle(form["title"].ToString());
        var audience = ReadAudience(form["audience"].ToString());
        var text = ReadText(form["text"].ToString(), form.Files.Count > 0);
        var readers = audience == CommunityAudience.Selected
            ? await FindReadersAsync(form["emails"].ToString(), viewer.Id, ct)
            : [];

        var post = new CommunityPost
        {
            AuthorId = viewer.Id, AuthorName = viewer.Name, AuthorRole = viewer.Role,
            Title = title, Text = text, Audience = audience,
        };
        post.Readers.AddRange(readers.Select(id => new CommunityReader { PostId = post.Id, UserId = id }));
        post.Attachments.AddRange(await CommunityUploads.ReadAsync(form.Files, post.Id, null, ct));
        db.CommunityPosts.Add(post);
        await db.SaveChangesAsync(ct);
        return post.Id;
    }

    public async Task EditPostAsync(Guid userId, Guid postId, CommunityPostUpdate update, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        var posts = VisiblePosts(viewer).Where(post => post.Id == postId && post.AuthorId == viewer.Id);
        var hasFiles = await posts.Select(post => (bool?)post.Attachments.Any(file => file.CommentId == null))
            .SingleOrDefaultAsync(ct) ?? throw PostNotFound();
        var title = ReadTitle(update.Title);
        var text = ReadText(update.Text, hasFiles);
        var audience = ReadAudience(update.Audience);
        var readers = audience == CommunityAudience.Selected ? await FindReadersAsync(update.Emails ?? "", viewer.Id, ct) : [];

        try
        {
            await SavePostChangeAsync(posts.Include(post => post.Readers), post =>
            {
                post.Title = title;
                post.Text = text;
                post.Audience = audience;
                post.EditVersion++;
                db.RemoveRange(post.Readers.Where(reader => !readers.Contains(reader.UserId)).ToArray());
                var existingIds = post.Readers.Select(reader => reader.UserId).ToHashSet();
                post.Readers.AddRange(readers.Where(id => !existingIds.Contains(id))
                    .Select(id => new CommunityReader { PostId = post.Id, UserId = id }));
            }, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException("Quyền xem vừa được cập nhật. Hãy mở lại bài đăng và thử lại.");
        }
    }

    public async Task AddCommentAsync(Guid userId, Guid postId, IFormCollection form, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        if (!await VisiblePosts(viewer).AnyAsync(post => post.Id == postId, ct))
            throw PostNotFound();

        var comment = new CommunityComment
        {
            PostId = postId, AuthorId = viewer.Id, AuthorName = viewer.Name, AuthorRole = viewer.Role,
            Text = ReadText(form["text"].ToString(), form.Files.Count > 0),
        };
        comment.Attachments.AddRange(await CommunityUploads.ReadAsync(form.Files, postId, comment.Id, ct));
        db.CommunityComments.Add(comment);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 547 })
        {
            if (!await db.CommunityPosts.AnyAsync(post => post.Id == postId, ct)) throw PostNotFound();
            throw;
        }
    }

    public async Task EditCommentAsync(Guid userId, Guid postId, Guid commentId, CommunityCommentUpdate update, CancellationToken ct)
    {
        var comments = await OwnedCommentsAsync(userId, postId, commentId, ct);
        var entry = await comments.Select(comment => new { Comment = comment, HasFiles = comment.Attachments.Any() })
            .SingleOrDefaultAsync(ct) ?? throw CommentNotFound();
        entry.Comment.Text = ReadText(update.Text, entry.HasFiles);
        await SaveCommentChangeAsync(ct);
    }

    public async Task DeleteCommentAsync(Guid userId, Guid postId, Guid commentId, CancellationToken ct)
    {
        var comments = await OwnedCommentsAsync(userId, postId, commentId, ct);
        var comment = await comments.Include(item => item.Attachments).SingleOrDefaultAsync(ct) ?? throw CommentNotFound();
        db.RemoveRange(comment.Attachments);
        db.CommunityComments.Remove(comment);
        await SaveCommentChangeAsync(ct);
    }

    private async Task<IQueryable<CommunityComment>> OwnedCommentsAsync(Guid userId, Guid postId, Guid commentId, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        return VisiblePosts(viewer).Where(post => post.Id == postId).SelectMany(post => post.Comments)
            .Where(comment => comment.Id == commentId && comment.AuthorId == viewer.Id).AsTracking();
    }

    private async Task SaveCommentChangeAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw CommentNotFound(); }
    }

    public async Task DeletePostAsync(Guid userId, Guid postId, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        var posts = VisiblePosts(viewer).Where(post => post.AuthorId == viewer.Id && post.Id == postId);
        await SavePostChangeAsync(posts, post => db.CommunityPosts.Remove(post), ct);
    }

    private async Task<CommunityPost> SavePostChangeAsync(IQueryable<CommunityPost> posts, Action<CommunityPost> change, CancellationToken ct)
    {
        while (true)
        {
            var post = await posts.AsTracking().SingleOrDefaultAsync(ct) ?? throw PostNotFound();
            change(post);
            try
            {
                await db.SaveChangesAsync(ct);
                return post;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    public async Task<CommunityAttachment> GetAttachmentAsync(Guid userId, Guid postId, Guid fileId, CancellationToken ct)
    {
        var viewer = await GetViewerAsync(userId, ct);
        return await VisiblePosts(viewer).Where(post => post.Id == postId).SelectMany(post => post.Attachments)
            .SingleOrDefaultAsync(file => file.Id == fileId, ct)
            ?? throw new NotFoundException("Không tìm thấy tệp đính kèm.");
    }

    private async Task<Viewer> GetViewerAsync(Guid userId, CancellationToken ct)
    {
        return await db.Users.Where(user => user.Id == userId && (user.Role == Roles.Student || user.Role == Roles.Teacher))
            .Select(user => new Viewer(user.Id, user.Name, user.Role)).SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("Cộng đồng dành cho tài khoản học sinh và giáo viên.");
    }

    private IQueryable<CommunityPost> VisiblePosts(Viewer viewer)
    {
        var roleAudience = viewer.Role == Roles.Teacher ? CommunityAudience.Teachers : CommunityAudience.Students;
        return db.CommunityPosts.AsNoTracking().Where(post => post.AuthorId == viewer.Id ||
            post.Audience == CommunityAudience.Everyone || post.Audience == roleAudience ||
            (post.Audience == CommunityAudience.Selected && post.Readers.Any(reader => reader.UserId == viewer.Id)));
    }

    private async Task<Guid[]> FindReadersAsync(string input, Guid authorId, CancellationToken ct)
    {
        var emails = input.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(email => email.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (emails.Length is 0 or > 50 || emails.Any(email => email.Length > 256 ||
            !System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email))
        {
            throw Invalid("emails", "Hãy nhập từ 1 đến 50 địa chỉ email hợp lệ, mỗi email trên một dòng hoặc cách nhau bằng dấu phẩy.");
        }

        var users = await db.Users.Where(user => emails.Contains(user.Email) &&
            (user.Role == Roles.Student || user.Role == Roles.Teacher))
            .Select(user => new { user.Id, user.Email }).ToListAsync(ct);
        var assigned = users.Where(user => emails.Contains(user.Email, StringComparer.Ordinal)).ToArray();
        if (assigned.Length != emails.Length)
            throw Invalid("emails", "Có email chưa đăng ký tài khoản học sinh hoặc giáo viên. Hãy kiểm tra lại danh sách.");

        var readers = assigned.Where(user => user.Id != authorId).Select(user => user.Id).ToArray();
        if (readers.Length == 0) throw Invalid("emails", "Hãy nhập email của ít nhất một người khác.");
        return readers;
    }

    private static string ReadTitle(string? value)
    {
        var title = value?.Trim() ?? "";
        if (title.Length is 0 or > 160) throw Invalid("title", "Hãy nhập tiêu đề từ 1 đến 160 ký tự.");
        return title;
    }

    private static CommunityAudience ReadAudience(string? value) => value switch
    {
        nameof(CommunityAudience.Everyone) => CommunityAudience.Everyone,
        nameof(CommunityAudience.Students) => CommunityAudience.Students,
        nameof(CommunityAudience.Teachers) => CommunityAudience.Teachers,
        nameof(CommunityAudience.Selected) => CommunityAudience.Selected,
        _ => throw Invalid("audience", "Hãy chọn nhóm được xem bài."),
    };

    private static string ReadText(string? value, bool hasFiles)
    {
        var text = value?.Trim() ?? "";
        if (text.Length > 8000) throw Invalid("text", "Nội dung tối đa 8.000 ký tự.");
        if (text.Length == 0 && !hasFiles) throw Invalid("text", "Hãy nhập nội dung hoặc đính kèm tệp.");
        return text;
    }

    private static int PageOffset(int page) => (Math.Clamp(page, 1, int.MaxValue / PageSize) - 1) * PageSize;

    private static CommunityPage<T> ToPage<T>(List<T> items) =>
        new(items.Take(PageSize).ToArray(), items.Count > PageSize);

    internal static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);

    private static NotFoundException PostNotFound() => new("Không tìm thấy bài đăng.");
    private static NotFoundException CommentNotFound() => new("Không tìm thấy bình luận.");

    private sealed record Viewer(Guid Id, string Name, string Role);
}
