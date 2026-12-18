using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Prometheus;
using System.Text;
using System.Threading.RateLimiting;
using VERCOM.Filters;
using VERCOM.Models;
using VERCOM.Security;
using VERCOM.Services;

var builder = WebApplication.CreateBuilder(args);



builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient("BccExchangeRates", client =>
{
    client.BaseAddress = new Uri("https://api.bc.gob.cu/");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("VERCOMERP/1.0");
});
builder.Services.AddScoped<IEntidadProvider, HttpContextEntidadProvider>();
builder.Services.AddSingleton<IEntidadDisplayService, EntidadDisplayService>();
builder.Services.AddScoped<AuditInterceptor>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IAdminService, AdminService>();
builder.Services.AddScoped<IBackupService, BackupService>();
builder.Services.AddScoped<IAccountingService, AccountingService>();
builder.Services.AddScoped<ITaxService, TaxService>();
builder.Services.AddScoped<IFixedAssetService, FixedAssetService>();
builder.Services.AddScoped<IReceivablesPayablesService, ReceivablesPayablesService>();
builder.Services.AddScoped<IHRService, HRService>();
builder.Services.AddScoped<IEmpleadoService, EmpleadoService>();
builder.Services.AddScoped<IPayrollService, PayrollService>();
builder.Services.AddScoped<IHRReportService, HRReportService>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<IWarehouseService, WarehouseService>();
builder.Services.AddScoped<IProductionService, ProductionService>();
builder.Services.AddScoped<IMaintenanceService, MaintenanceService>();
builder.Services.AddScoped<IContractService, ContractService>();
builder.Services.AddScoped<ICommercialService, CommercialService>();
builder.Services.AddScoped<IPurchaseService, PurchaseService>();
builder.Services.AddScoped<ISalesService, SalesService>();
builder.Services.AddScoped<IPricingService, PricingService>();
builder.Services.AddScoped<IIntelligenceService, IntelligenceService>();
builder.Services.AddScoped<IPosService, PosService>();
builder.Services.AddScoped<IReportingService, ReportingService>();
builder.Services.AddScoped<IClosureService, ClosureService>();
builder.Services.AddScoped<ICashBankService, CashBankService>();
builder.Services.AddScoped<IParametroSistemaService, ParametroSistemaService>();
builder.Services.AddScoped<IConsecutivoService, ConsecutivoService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IFileStorageService, FileStorageService>();
builder.Services.AddScoped<IExportService, ExportService>();
builder.Services.AddScoped<IImportacionService, ImportacionService>();
builder.Services.AddScoped<IExchangeRateService, ExchangeRateService>();

// Servicios POS (JWT / API móvil)
builder.Services.AddScoped<PosAuthService>();
builder.Services.AddScoped<PosTokenValidator>();
builder.Services.AddScoped<PosCatalogoService>();
builder.Services.AddScoped<ArqueoCajaContableService>();
builder.Services.AddScoped<PosCajaService>();
builder.Services.AddScoped<PosSincronizacionService>();
builder.Services.AddScoped<PosSeguridadService>();
builder.Services.AddScoped<PosConfigService>();
builder.Services.AddScoped<PosInventarioService>();

builder.Services.AddSignalR();

// Workers de Fondo
builder.Services.AddHostedService<PosSyncBackgroundWorker>();
builder.Services.AddHostedService<BackupBackgroundWorker>();

// Seguridad avanzada
builder.Services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    options.UseSqlServer(connectionString)
           .AddInterceptors(sp.GetRequiredService<AuditInterceptor>());
});

builder.Configuration.AddKeyPerFile("/run/secrets", optional: true);
var jwtSecret = builder.Configuration["Jwt:SecretKey"];
var jwtIssuer = builder.Configuration["Jwt:Issuer"];
var jwtAudience = builder.Configuration["Jwt:Audience"];

if (string.IsNullOrWhiteSpace(jwtSecret))
{
    const string secretPath = "/run/secrets/jwt_key";
    if (File.Exists(secretPath))
    {
        jwtSecret = File.ReadAllText(secretPath).Trim();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Jwt:SecretKey"] = jwtSecret });
    }
}

if (string.IsNullOrWhiteSpace(jwtSecret))
    throw new InvalidOperationException("Configure Jwt:SecretKey o monte el secreto /run/secrets/jwt_key.");

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };
        options.Events = new JwtBearerEvents
        {
            // Revocación inmediata: un token emitido deja de valer si la cuenta se
            // desactiva o si la contraseña cambió después de emitirlo.
            OnTokenValidated = async context =>
            {
                var subject = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (!Guid.TryParse(subject, out var usuarioId))
                {
                    context.Fail("Token sin identificador de usuario.");
                    return;
                }

                var huella = context.Principal?.FindFirst(PosTokenValidator.PasswordStampClaim)?.Value;
                var validador = context.HttpContext.RequestServices.GetRequiredService<PosTokenValidator>();
                if (!await validador.IsValidAsync(usuarioId, huella, context.HttpContext.RequestAborted))
                    context.Fail("La cuenta está inactiva o la contraseña cambió.");
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("pos_gestionar_usuarios", policy => policy.RequireClaim("Permission", "gestionar_usuarios"));
    options.AddPolicy("pos_configuracion", policy => policy.RequireClaim("Permission", "configuracion"));
    // Permiso real del POS (código en minúsculas, sin puntos): el proveedor dinámico no lo
    // reconoce como permiso, así que se registra para gatear el terminal de venta.
    options.AddPolicy("vender", policy => policy.AddRequirements(new PermissionRequirement("vender")));
});

// Add services to the container.
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<MustChangePasswordFilter>();
});

// Límites de peticiones para el terminal POS: el login y la auto-configuración anónima
// (identificador de hardware) son los dos puntos que un atacante puede martillar.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    static string Ip(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "sin-ip";

    options.AddPolicy("pos-login", context => RateLimitPartition.GetFixedWindowLimiter(
        Ip(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("pos-config", context => RateLimitPartition.GetFixedWindowLimiter(
        Ip(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("pos-api", context => RateLimitPartition.GetFixedWindowLimiter(
        Ip(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 600,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.AddHealthChecks();
var app = builder.Build();

app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

// Seed database
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    await SeedData.Initialize(services);
    await PosApiSeed.Initialize(services);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

app.UseHttpMetrics();        // ← métricas HTTP automáticas

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();        // ← métricas HTTP automáticas

app.UseAuthentication();
app.UseAuthorization();

app.MapHub<VERCOM.Hubs.NotificationHub>("/notificationHub");

app.MapHealthChecks("/health");
app.MapMetrics("/metrics").RequireAuthorization();  // ← endpoint /metrics (solo autenticado)

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();
