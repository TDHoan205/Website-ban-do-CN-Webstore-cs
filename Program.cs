using Microsoft.EntityFrameworkCore;
using Webstore.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Webstore.Services;
using Webstore.Services.AI;

namespace Webstore
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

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
                })
                .AddNewtonsoftJson(options =>
                {
                    options.SerializerSettings.ReferenceLoopHandling = Newtonsoft.Json.ReferenceLoopHandling.Ignore;
                });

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
                app.Use(async (context, next) =>
                {
                    context.Response.Headers["Content-Security-Policy"] = "default-src 'self' 'unsafe-inline' 'unsafe-eval' data: blob: https:; img-src 'self' data: https: http: blob:; connect-src 'self' https: http: ws: wss:;";
                    await next();
                });
            }
            else
            {
                app.UseExceptionHandler("/Home/Error");
                app.UseHsts();
            }

            app.UseStaticFiles();

            // Response Caching for performance
            app.UseResponseCaching();

            app.UseRouting();

            app.UseSession();
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Shop}/{action=Index}/{id?}");

            app.Run();
        }
    }
}
