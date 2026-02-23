using MaxContact.Core;
using MaxContact.Core.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Find repo root by walking up from CWD looking for MaxContactParser.sln
var repoRoot = Directory.GetCurrentDirectory();
while (repoRoot != null && !File.Exists(Path.Combine(repoRoot, "MaxContactParser.sln")))
    repoRoot = Path.GetDirectoryName(repoRoot);
repoRoot ??= Directory.GetCurrentDirectory();

builder.Services.AddMaxContact(options =>
{
    options.SessionsDir = Path.Combine(AppContext.BaseDirectory, "sessions");
    options.ImgDir = Path.Combine(repoRoot, "img");
    options.PrintQrToConsole = true;
});

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "MaxContact API v1");
    c.RoutePrefix = string.Empty;
});

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

// On startup, print info
var logger = app.Services.GetRequiredService<ILogger<Program>>();
var maxOptions = app.Services.GetRequiredService<MaxContactOptions>();
logger.LogInformation("MaxContact API started. Sessions dir: {Dir}", maxOptions.SessionsDir);
logger.LogInformation("POST /api/auth/start - Start QR auth");
logger.LogInformation("GET  /api/auth/qr/{{sessionId}} - Get QR code");
logger.LogInformation("GET  /api/auth/status/{{sessionId}} - Check auth status");

app.Run();
