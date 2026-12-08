using AuthService.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace AuthService.Api.Community;

public enum CommunityAudience
{
    Everyone,
    Students,
    Teachers,
    Selected,
}

public sealed class CommunityPost
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid AuthorId { get; init; }
    public required string AuthorName { get; init; }
    public required string AuthorRole { get; init; }
    public required string Title { get; set; }
    public required string Text { get; set; }
    public CommunityAudience Audience { get; set; }
    public long EditVersion { get; set; }
    public long ViewCount { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public List<CommunityReader> Readers { get; init; } = [];
    public List<CommunityAttachment> Attachments { get; init; } = [];
    public List<CommunityComment> Comments { get; init; } = [];
}

public sealed class CommunityComment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PostId { get; init; }
    public Guid AuthorId { get; init; }
    public required string AuthorName { get; init; }
    public required string AuthorRole { get; init; }
    public required string Text { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public List<CommunityAttachment> Attachments { get; init; } = [];
}

public sealed class CommunityReader
{
    public Guid PostId { get; init; }
    public Guid UserId { get; init; }
}

public sealed class CommunityAttachment
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PostId { get; init; }
    public Guid? CommentId { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required byte[] Content { get; init; }
}

internal static class CommunityModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CommunityPost>(entity =>
        {
            entity.ToTable("community_posts");
            entity.Property(post => post.ViewCount).IsConcurrencyToken();
            entity.Property(post => post.EditVersion).IsConcurrencyToken();
            entity.Property(post => post.AuthorName).HasMaxLength(256);
            entity.Property(post => post.AuthorRole).HasMaxLength(32);
            entity.Property(post => post.Title).HasMaxLength(160);
            entity.Property(post => post.Text).HasMaxLength(8000);
            entity.HasIndex(post => new { post.CreatedAt, post.Id });
            entity.HasOne<User>().WithMany().HasForeignKey(post => post.AuthorId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CommunityComment>(entity =>
        {
            entity.ToTable("community_comments");
            entity.Property(comment => comment.AuthorName).HasMaxLength(256);
            entity.Property(comment => comment.AuthorRole).HasMaxLength(32);
            entity.Property(comment => comment.Text).HasMaxLength(8000);
            entity.HasIndex(comment => new { comment.PostId, comment.CreatedAt, comment.Id });
            entity.HasOne<User>().WithMany().HasForeignKey(comment => comment.AuthorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CommunityPost>().WithMany(post => post.Comments).HasForeignKey(comment => comment.PostId);
        });

        modelBuilder.Entity<CommunityReader>(entity =>
        {
            entity.ToTable("community_readers");
            entity.HasKey(reader => new { reader.PostId, reader.UserId });
            entity.HasOne<User>().WithMany().HasForeignKey(reader => reader.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CommunityPost>().WithMany(post => post.Readers).HasForeignKey(reader => reader.PostId);
        });

        modelBuilder.Entity<CommunityAttachment>(entity =>
        {
            entity.ToTable("community_attachments");
            entity.Property(attachment => attachment.FileName).HasMaxLength(255);
            entity.Property(attachment => attachment.ContentType).HasMaxLength(100);
            entity.HasOne<CommunityPost>().WithMany(post => post.Attachments).HasForeignKey(attachment => attachment.PostId);
            // The post owns all files, including comment files, so a post deletion has one cascade path per file.
            entity.HasOne<CommunityComment>().WithMany(comment => comment.Attachments)
                .HasPrincipalKey(comment => new { comment.PostId, comment.Id })
                .HasForeignKey(attachment => new { attachment.PostId, attachment.CommentId })
                .OnDelete(DeleteBehavior.NoAction);
        });
    }
}
