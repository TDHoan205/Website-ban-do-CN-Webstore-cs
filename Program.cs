using FluentValidation;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using Serilog.Events;
using Webstore.Data;
using Webstore.Infrastructure;
using Webstore.Services;
using Webstore.Services.AI;

namespace Webstore
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // ── Structured logging (Serilog): console + file xoay vòng theo ngày ─────────────────
            builder.Host.UseSerilog((context, services, configuration) => configuration
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", "Webstore")
                .ReadFrom.Configuration(context.Configuration)
                .WriteTo.Console()
                .WriteTo.File(
                    path: Path.Combine(context.HostingEnvironment.ContentRootPath, "logs", "webstore-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 14,
                    fileSizeLimitBytes: 20 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}"));

            // Add Memory Cache for performance
            builder.Services.AddMemoryCache(options =>
            {
                options.ExpirationScanFrequency = TimeSpan.FromMinutes(5);
            });

            // Add Response Caching
            builder.Services.AddResponseCaching(options =>
            {
                options.MaximumBodySize = 1024 * 1024; // 1MB
                options.UseCaseSensitivePaths = false;
            });

            // Add services to the container.
            builder.Services.AddControllersWithViews()
                .AddMvcOptions(options =>
                {
                    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute());
                    // Chạy FluentValidation cho mọi request model đã đăng ký validator
                    options.Filters.Add<FluentValidationActionFilter>();
                })
                .AddNewtonsoftJson(options =>
                {
                    options.SerializerSettings.ReferenceLoopHandling = Newtonsoft.Json.ReferenceLoopHandling.Ignore;
                });

            // FluentValidation validators (tự đăng ký mọi AbstractValidator trong assembly)
            builder.Services.AddValidatorsFromAssemblyContaining<Webstore.Validators.PlaceOrderRequestValidator>();
            builder.Services.AddScoped<FluentValidationActionFilter>();

            // Swagger/OpenAPI
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen(options =>
            {
                options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
                {
                    Title = "Webstore API",
                    Version = "v1",
                    Description = "API của website bán đồ công nghệ (chat AI, giỏ hàng, đặt hàng...)."
                });

                // Chỉ đưa vào tài liệu các action thật sự là API:
                // route bắt đầu bằng /api hoặc có tham số nhận JSON body ([FromBody]).
                options.DocInclusionPredicate((docName, api) => api.HttpMethod != null && api.RelativePath != null);
            });

            // Health checks: app sống + database kết nối được
            builder.Services.AddHealthChecks()
                .AddDbContextCheck<ApplicationDbContext>("database", tags: new[] { "ready" });

            // Cấu hình CORS: mặc định không cho origin lạ nào gọi API
            builder.Services.AddCors(options =>
            {
                options.AddDefaultPolicy(policy =>
                {
                    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
                    if (allowedOrigins.Length > 0)
                    {
                        policy.WithOrigins(allowedOrigins)
                              .AllowAnyHeader()
                              .AllowAnyMethod()
                              .AllowCredentials();
                    }
                    else
                    {
                        // Không cấu hình origin -> chỉ cho same-origin (không thêm header CORS)
                        policy.WithOrigins("http://localhost:5000", "https://localhost:5001");
                    }
                });
            });

            // Rate limiting cho các endpoint nhạy cảm
            builder.Services.AddAppRateLimiting();

            // Configure FormOptions cho phép ảnh base64 nhưng vẫn có giới hạn an toàn
            builder.Services.Configure<FormOptions>(options =>
            {
                options.ValueLengthLimit = 20 * 1024 * 1024;      // 20MB cho field base64
                options.MultipartBodyLengthLimit = 50L * 1024 * 1024; // 50MB cho toàn request
                options.MemoryBufferThreshold = 1024 * 1024;       // buffer tối đa 1MB trong RAM
            });

            // Add session support
            builder.Services.AddDistributedMemoryCache();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddSession(options =>
            {
                options.IdleTimeout = TimeSpan.FromMinutes(30);
                options.Cookie.HttpOnly = true;
                options.Cookie.IsEssential = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
            });

            // EF Core DbContext
            builder.Services.AddDbContext<Webstore.Data.ApplicationDbContext>(options =>
                options.UseSqlServer(
                    builder.Configuration.GetConnectionString("DefaultConnection"),
                    sqlOptions => sqlOptions.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null)));

            // Cookie Authentication
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options =>
                {
                    options.LoginPath = "/Auth/Login";
                    options.LogoutPath = "/Auth/Logout";
                    options.AccessDeniedPath = "/Auth/Login";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    // Chỉ bắt buộc HTTPS khi chạy production; dev chạy http localhost vẫn đăng nhập được
                    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                        ? CookieSecurePolicy.SameAsRequest
                        : CookieSecurePolicy.Always;
                    options.SlidingExpiration = true;
                    options.ExpireTimeSpan = TimeSpan.FromHours(8);
                });

            // Register AI Services - Switch to Groq for Chat, keep Gemini for Embedding
            builder.Services.AddSingleton<GeminiService>();
            builder.Services.AddSingleton<IGeminiService, GroqService>();
            builder.Services.AddScoped<Webstore.Services.AI.EmbeddingService>();
            builder.Services.AddScoped<Webstore.Services.AI.KnowledgeBaseService>();
            builder.Services.AddScoped<Webstore.Services.AI.IntentDetectionService>();
            builder.Services.AddScoped<Webstore.Services.AI.RAGEngineService>();
            builder.Services.AddScoped<Webstore.Services.AI.AIResponseService>();
            builder.Services.AddScoped<IToolDispatcherService, GeminiToolDispatcherService>();
            builder.Services.AddScoped<IAIAgentService, AIAgentService>();
            builder.Services.AddScoped<IOrchestratorService, OrchestratorService>();

            // Register Repositories
            builder.Services.AddScoped(typeof(Webstore.Data.Repositories.IRepository<>), typeof(Webstore.Data.Repositories.GenericRepository<>));
            builder.Services.AddScoped<Webstore.Data.Repositories.IProductRepository, Webstore.Data.Repositories.ProductRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.IOrderRepository, Webstore.Data.Repositories.OrderRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.ICategoryRepository, Webstore.Data.Repositories.CategoryRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.ISupplierRepository, Webstore.Data.Repositories.SupplierRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.IInventoryRepository, Webstore.Data.Repositories.InventoryRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.IAccountRepository, Webstore.Data.Repositories.AccountRepository>();
            builder.Services.AddScoped<Webstore.Data.Repositories.IEmployeeRepository, Webstore.Data.Repositories.EmployeeRepository>();

            // Register Shop Services
            builder.Services.AddScoped<Webstore.Services.IProductService, Webstore.Services.ProductService>();
            builder.Services.AddScoped<Webstore.Services.ICartService, Webstore.Services.CartService>();
            builder.Services.AddScoped<Webstore.Services.IOrderService, Webstore.Services.OrderService>();
            builder.Services.AddScoped<Webstore.Services.IInventoryService, Webstore.Services.InventoryService>();
            builder.Services.AddScoped<Webstore.Services.ISupplierService, Webstore.Services.SupplierService>();
            builder.Services.AddScoped<Webstore.Services.IStatisticsService, Webstore.Services.StatisticsService>();
            builder.Services.AddScoped<Webstore.Services.IAccountService, Webstore.Services.AccountService>();
            builder.Services.AddScoped<Webstore.Services.ICategoryService, Webstore.Services.CategoryService>();
            builder.Services.AddSingleton<IEmailService, Webstore.Services.EmailService>();

            var app = builder.Build();

            // Khởi tạo / nâng cấp schema + seed dữ liệu (xem Data/DatabaseBootstrapper.cs)
            await DatabaseBootstrapper.EnsureSchemaAsync(app.Services);

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();

                // Swagger chỉ mở ở môi trường dev
                app.UseSwagger();
                app.UseSwaggerUI(options =>
                {
                    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Webstore API v1");
                    options.RoutePrefix = "swagger";
                });
            }
            else
            {
                app.UseExceptionHandler("/Home/Error");
                app.UseHsts();
            }

            // Ghi log mỗi request (method, path, status, thời gian xử lý)
            app.UseSerilogRequestLogging(options =>
            {
                options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} -> {StatusCode} ({Elapsed:0.0} ms)";
                options.GetLevel = (httpContext, elapsed, ex) => ex != null
                    ? LogEventLevel.Error
                    : httpContext.Response.StatusCode >= 500
                        ? LogEventLevel.Error
                        : httpContext.Response.StatusCode >= 400
                            ? LogEventLevel.Warning
                            : LogEventLevel.Information;
            });

            // Security headers cho mọi response
            app.Use(async (context, next) =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["X-Frame-Options"] = "SAMEORIGIN";
                headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

                if (app.Environment.IsDevelopment())
                {
                    headers["Content-Security-Policy"] = "default-src 'self' 'unsafe-inline' 'unsafe-eval' data: blob: https:; img-src 'self' data: https: http: blob:; connect-src 'self' https: http: ws: wss:;";
                }

                await next();
            });

            app.UseStaticFiles();

            // Response Caching for performance
            app.UseResponseCaching();

            app.UseRouting();

            app.UseCors();

            // Rate limiter phải đứng sau routing, trước authentication
            app.UseRateLimiter();

            app.UseSession();
            app.UseAuthentication();
            app.UseAuthorization();

            // Health checks: /health (tổng quát), /health/ready (kèm database)
            app.MapHealthChecks("/health", new HealthCheckOptions
            {
                ResponseWriter = WriteHealthResponse
            });
            app.MapHealthChecks("/health/ready", new HealthCheckOptions
            {
                Predicate = check => check.Tags.Contains("ready"),
                ResponseWriter = WriteHealthResponse
            });

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Shop}/{action=Index}/{id?}");

            app.Run();
        }

        private static Task WriteHealthResponse(HttpContext context, HealthReport report)
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            return context.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds),
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    durationMs = Math.Round(e.Value.Duration.TotalMilliseconds),
                    error = e.Value.Exception?.Message
                })
            });
        }
    }
}
