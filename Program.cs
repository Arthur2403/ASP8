using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using PostCachingApi;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Data Source=posts_cache.db";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString));

builder.Services.AddMemoryCache();
builder.Services.AddScoped<PostService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();

    if (!await db.Posts.AnyAsync())
    {
        var initialTime = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        db.Posts.AddRange(
            new Post
            {
                Title = "First Post",
                Content = "Initial content for caching demonstration.",
                UpdatedAt = initialTime
            },
            new Post
            {
                Title = "Second Post",
                Content = "Another post for testing Last-Modified.",
                UpdatedAt = initialTime
            });
        await db.SaveChangesAsync();
    }
}

app.MapGet("/api/posts/{id:int}", async (
    int id,
    HttpContext context,
    PostService postService,
    ILogger<Program> logger,
    CancellationToken ct) =>
{
    var post = await postService.GetByIdAsync(id, ct);
    if (post is null)
    {
        return Results.NotFound();
    }

    var lastModifiedUtc = new DateTimeOffset(
        post.UpdatedAt.Year,
        post.UpdatedAt.Month,
        post.UpdatedAt.Day,
        post.UpdatedAt.Hour,
        post.UpdatedAt.Minute,
        post.UpdatedAt.Second,
        TimeSpan.Zero);

    context.Response.Headers[HeaderNames.LastModified] = lastModifiedUtc.ToString("R");
    context.Response.Headers[HeaderNames.CacheControl] = "public, max-age=0, must-revalidate";

    if (context.Request.Headers.TryGetValue(HeaderNames.IfModifiedSince, out var ifModifiedSinceHeader) &&
        DateTimeOffset.TryParseExact(
            ifModifiedSinceHeader.ToString(),
            "R",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal,
            out var clientModifiedSince))
    {
        if (lastModifiedUtc <= clientModifiedSince)
        {
            logger.LogInformation(
                "[HTTP 304] Post #{PostId} not modified since {IfModifiedSince}. Browser reuses cached response.",
                id,
                clientModifiedSince);
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        logger.LogInformation(
            "[HTTP 200 NEWER VERSION] Post #{PostId} has newer UpdatedAt ({ServerTime:O}) than client ({ClientTime:O}). Sending fresh body.",
            id,
            lastModifiedUtc,
            clientModifiedSince);
    }

    return Results.Ok(post);
});

app.MapPut("/api/posts/{id:int}", async (
    int id,
    UpdatePostRequest request,
    PostService postService,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Content))
    {
        return Results.BadRequest(new { error = "Title and Content are required." });
    }

    var updated = await postService.UpdateAsync(id, request, ct);
    if (updated is null)
    {
        return Results.NotFound();
    }

    return Results.Ok(updated);
});

app.Run();