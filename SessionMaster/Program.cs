using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SessionMaster.Data;
using SessionMaster.Tools;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<SessionFolderReader>();

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<BrowseTools>()
    .WithTools<ContextTools>()
    .WithTools<ResumeTools>()
    .WithTools<MergeTools>()
    .WithTools<CleanTools>();

await builder.Build().RunAsync();
