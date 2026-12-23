using System.Reflection;
using LogAnalyzer.Platform.Services;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// Настройки сервисов из appsettings.json (на Amvera переопределяются переменными окружения,
// например Services__PartnerApi__BaseUrl)
builder.Services.Configure<ServiceOptions>(IntegrationService.LogAnalyzerClient,
    builder.Configuration.GetSection("Services:LogAnalyzerApi"));
builder.Services.Configure<ServiceOptions>(IntegrationService.PartnerClient,
    builder.Configuration.GetSection("Services:PartnerApi"));

// HTTP-клиенты для обращения к внешним API
void AddApiClient(string name, string section)
{
    builder.Services.AddHttpClient(name, client =>
    {
        var o = builder.Configuration.GetSection(section).Get<ServiceOptions>() ?? new ServiceOptions();
        if (o.IsConfigured) client.BaseAddress = new Uri(o.BaseUrl);
        client.Timeout = TimeSpan.FromSeconds(o.TimeoutSeconds > 0 ? o.TimeoutSeconds : 15);
        client.DefaultRequestHeaders.Add("Accept", "application/json");
    });
}
AddApiClient(IntegrationService.LogAnalyzerClient, "Services:LogAnalyzerApi");
AddApiClient(IntegrationService.PartnerClient, "Services:PartnerApi");

builder.Services.AddScoped<IntegrationService>();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "LogAnalyzer Platform",
        Version = "v1",
        Description = "Веб-платформа, объединяющая LogAnalyzer API (анализ журнала регистрации 1С) и API одногруппника."
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    options.IncludeXmlComments(xml, includeControllerXmlComments: true);
});

// CORS: интерфейс на Netlify обращается к платформе с другого домена
var origins = (builder.Configuration["Cors:Origins"] ?? "*")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (origins.Contains("*")) p.AllowAnyOrigin();
    else p.WithOrigins(origins);
    p.AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Content-Disposition");
}));

var app = builder.Build();

// Любая необработанная ошибка возвращается пользователю в виде JSON
app.UseExceptionHandler(errApp => errApp.Run(async ctx =>
{
    ctx.Response.StatusCode = 500;
    await ctx.Response.WriteAsJsonAsync(new { error = "Внутренняя ошибка платформы. Попробуйте позже." });
}));

app.UseCors();

// Для локальной проверки платформа может отдать интерфейс из папки ../frontend по адресу /app
// (на Netlify интерфейс публикуется отдельно, в Docker-образ эта папка не попадает)
var frontendDir = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "frontend"));
if (Directory.Exists(frontendDir))
{
    var provider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(frontendDir);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider, RequestPath = "/app" });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/app" });
}
app.UseSwagger();
app.UseSwaggerUI(o => o.DocumentTitle = "LogAnalyzer Platform — API");
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

app.Run();
