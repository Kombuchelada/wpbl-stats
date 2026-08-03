using Microsoft.EntityFrameworkCore;
using WpblStats.Data;
using WpblStats.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents();
builder.Services.AddDbContext<WpblDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("wpbl")));

var app = builder.Build();

await WpblDatabase.MigrateAsync(app.Services);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>();

app.Run();

// Exposes the entry point to WebApplicationFactory in the seam-1 test harness.
public partial class Program;
