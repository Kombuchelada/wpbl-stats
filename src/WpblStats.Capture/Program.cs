using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WpblStats.Capture;

// Capture's whole job is to be listening. It runs forever, alone in its container, and is
// restarted by hand at a chosen hour rather than by a deploy (ADR-0003).
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFeedCapture(builder.Configuration);
await builder.Build().RunAsync();
