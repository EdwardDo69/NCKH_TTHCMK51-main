using System.Security.Claims;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Common;

namespace AuthService.Api.Community;

internal static class CommunityEndpoints
{
    public static void MapCommunityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/auth/community/posts").WithTags("Community").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });

        group.MapGet("/", async (int? page, ClaimsPrincipal principal, CommunityService community, CancellationToken ct) =>
            Ok(await community.ListAsync(principal.GetUserId(), page ?? 1, ct)));

        group.MapGet("/{postId:guid}", async (Guid postId, int? page, bool? countView, ClaimsPrincipal principal,
            CommunityService community, CancellationToken ct) =>
            Ok(await community.GetThreadAsync(principal.GetUserId(), postId, page ?? 1, countView ?? true, ct)));

        group.MapPost("/", async (HttpRequest request, ClaimsPrincipal principal, CommunityService community, CancellationToken ct) =>
        {
            var id = await community.CreatePostAsync(principal.GetUserId(), await ReadFormAsync(request, ct), ct);
            return Results.Created($"/api/v1/auth/community/posts/{id}", ApiResponse<object>.Ok(new { id }));
        });

        group.MapPost("/{postId:guid}/comments", async (Guid postId, HttpRequest request, ClaimsPrincipal principal,
            CommunityService community, CancellationToken ct) =>
        {
            await community.AddCommentAsync(principal.GetUserId(), postId, await ReadFormAsync(request, ct), ct);
            return Results.Ok(ApiResponse.Ok());
        });

        group.MapPut("/{postId:guid}", async (Guid postId, CommunityPostUpdate update, ClaimsPrincipal principal,
            CommunityService community, CancellationToken ct) =>
        {
            await community.EditPostAsync(principal.GetUserId(), postId, update, ct);
            return Results.Ok(ApiResponse.Ok());
        });

        group.MapPut("/{postId:guid}/comments/{commentId:guid}", async (Guid postId, Guid commentId, CommunityCommentUpdate update,
            ClaimsPrincipal principal, CommunityService community, CancellationToken ct) =>
        {
            await community.EditCommentAsync(principal.GetUserId(), postId, commentId, update, ct);
            return Results.Ok(ApiResponse.Ok());
        });

        group.MapDelete("/{postId:guid}/comments/{commentId:guid}", async (Guid postId, Guid commentId,
            ClaimsPrincipal principal, CommunityService community, CancellationToken ct) =>
        {
            await community.DeleteCommentAsync(principal.GetUserId(), postId, commentId, ct);
            return Results.Ok(ApiResponse.Ok());
        });

        group.MapDelete("/{postId:guid}", async (Guid postId, ClaimsPrincipal principal, CommunityService community,
            CancellationToken ct) =>
        {
            await community.DeletePostAsync(principal.GetUserId(), postId, ct);
            return Results.Ok(ApiResponse.Ok());
        });

        group.MapGet("/{postId:guid}/files/{fileId:guid}", async (Guid postId, Guid fileId, HttpContext context,
            CommunityService community, CancellationToken ct) =>
        {
            var file = await community.GetAttachmentAsync(context.User.GetUserId(), postId, fileId, ct);
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(file.Content, file.ContentType, file.FileName);
        });
    }

    private static IResult Ok<T>(T value) => Results.Ok(ApiResponse<T>.Ok(value));

    private static async Task<IFormCollection> ReadFormAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw CommunityService.Invalid("form", "Dữ liệu biểu mẫu không hợp lệ.");
        try
        {
            return await request.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            throw CommunityService.Invalid("form", "Không đọc được dữ liệu gửi lên. Hãy kiểm tra nội dung và tệp đính kèm.");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw CommunityService.Invalid("files", "Tổng dung lượng tệp đính kèm tối đa 5 MB.");
        }
    }
}
