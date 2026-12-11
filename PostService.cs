using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace PostCachingApi;

public sealed class PostService
{
    private const string CacheKeyPrefix = "post_";
    private readonly AppDbContext _dbContext;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PostService> _logger;

    public PostService(
        AppDbContext dbContext,
        IMemoryCache cache,
        ILogger<PostService> logger)
    {
        _dbContext = dbContext;
        _cache = cache;
        _logger = logger;
    }

    public async Task<Post?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var cacheKey = $"{CacheKeyPrefix}{id}";

        if (_cache.TryGetValue(cacheKey, out Post? cachedPost) && cachedPost is not null)
        {
            _logger.LogInformation(
                "[CACHE HIT] Post #{PostId} served from cache without hitting database. UpdatedAt={UpdatedAt:O}",
                id,
                cachedPost.UpdatedAt);

            return new Post
            {
                Id = cachedPost.Id,
                Title = cachedPost.Title,
                Content = cachedPost.Content,
                UpdatedAt = cachedPost.UpdatedAt
            };
        }

        _logger.LogInformation("[DB QUERY] Executing database query for Post #{PostId}...", id);

        var post = await _dbContext.Posts
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (post is null)
        {
            return null;
        }

        post.UpdatedAt = DateTime.SpecifyKind(post.UpdatedAt, DateTimeKind.Utc);

        _cache.Set(cacheKey, post, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(10)
        });

        return new Post
        {
            Id = post.Id,
            Title = post.Title,
            Content = post.Content,
            UpdatedAt = post.UpdatedAt
        };
    }

    public async Task<Post?> UpdateAsync(int id, UpdatePostRequest request, CancellationToken ct = default)
    {
        _logger.LogInformation("[DB QUERY] Updating Post #{PostId} in database...", id);

        var post = await _dbContext.Posts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post is null)
        {
            return null;
        }

        post.Title = request.Title.Trim();
        post.Content = request.Content.Trim();
        post.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(ct);

        var cacheKey = $"{CacheKeyPrefix}{id}";
        _cache.Remove(cacheKey);

        _logger.LogInformation(
            "[CACHE INVALIDATED] Removed Post #{PostId} from cache. New UpdatedAt={UpdatedAt:O}",
            id,
            post.UpdatedAt);

        return post;
    }
}