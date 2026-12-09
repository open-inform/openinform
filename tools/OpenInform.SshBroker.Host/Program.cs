using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenInform.Server.Ssh;
using OpenInform.SshBroker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<SshBrokerOptions>(builder.Configuration.GetSection(SshBrokerOptions.SectionName));
builder.Services.AddSingleton<Func<SshTransportOptions, ISshTransport>>(
    _ => options => new SshNetTransport(options));
builder.Services.AddHostedService<SshBrokerServer>();
await builder.Build().RunAsync();
