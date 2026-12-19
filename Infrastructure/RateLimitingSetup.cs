using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Webstore.Infrastructure
{
    /// <summary>
    /// Cấu hình rate limiting cho các endpoint nhạy cảm:
    /// - auth: chống brute-force đăng nhập / đăng ký / quên mật khẩu (theo IP)
    /// - chat: chống spam gọi AI (theo tài khoản, khách vãng lai theo IP)
    /// - api : giới hạn chung cho các API tốn tài nguyên (đặt hàng, kiểm tra thanh toán...)
    /// </summary>
    public static class RateLimitingSetup
    {
        public const string AuthPolicy = "auth";
        public const string ChatPolicy = "chat";
        public const string ApiPolicy = "api";

        public static IServiceCollection AddAppRateLimiting(this IServiceCollection services)
        {
            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                // 10 lần / phút / IP cho các form đăng nhập, đăng ký, đặt lại mật khẩu
                options.AddPolicy(AuthPolicy, httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(ClientKey(httpContext), _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

                // 20 tin nhắn / phút cho chat AI (sliding window mượt hơn fixed window)
                options.AddPolicy(ChatPolicy, httpContext =>
                    RateLimitPartition.GetSlidingWindowLimiter(UserKey(httpContext), _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 4,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

                // 30 request / phút, burst tối đa 10 cho các API tốn tài nguyên
                options.AddPolicy(ApiPolicy, httpContext =>
                    RateLimitPartition.GetTokenBucketLimiter(UserKey(httpContext), _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = 10,
                        TokensPerPeriod = 30,
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

                options.OnRejected = WriteRejectionAsync;
            });

            return services;
        }

        private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
        {
            var http = context.HttpContext;

            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
            }

            const string message = "Bạn thao tác quá nhanh. Vui lòng thử lại sau ít phút.";

            if (WantsJson(http.Request))
            {
                http.Response.ContentType = "application/json; charset=utf-8";
                await http.Response.WriteAsJsonAsync(new { success = false, error = message }, cancellationToken);
            }
            else
            {
                http.Response.ContentType = "text/html; charset=utf-8";
                await http.Response.WriteAsync(
                    "<!doctype html><html lang=\"vi\"><head><meta charset=\"utf-8\"><title>Quá nhiều yêu cầu</title></head>" +
                    "<body style=\"font-family:system-ui;text-align:center;padding:60px\">" +
                    "<h1>429 - Quá nhiều yêu cầu</h1>" +
                    $"<p>{WebUtility.HtmlEncode(message)}</p>" +
                    "<p><a href=\"/\">Về trang chủ</a></p></body></html>",
                    cancellationToken);
            }

            context.Lease.Dispose();
        }

        private static bool WantsJson(HttpRequest request)
        {
            if (request.Path.StartsWithSegments("/api")) return true;
            if (string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)) return true;
            if (request.HasJsonContentType()) return true;
            return request.GetTypedHeaders().Accept?.Any(a =>
                a.MediaType.Value?.Contains("json", StringComparison.OrdinalIgnoreCase) == true) == true;
        }

        private static string ClientKey(HttpContext httpContext)
        {
            var ip = httpContext.Connection.RemoteIpAddress;
            if (ip == null) return "unknown";
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return ip.ToString();
        }

        private static string UserKey(HttpContext httpContext)
        {
            var accountId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
            return string.IsNullOrEmpty(accountId) ? "ip:" + ClientKey(httpContext) : "user:" + accountId;
        }
    }
}
