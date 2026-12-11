using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;
using MudBlazor.Services;
using Templing;
using Templing.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddMudServices(c =>
{
    c.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomRight;
    c.SnackbarConfiguration.ShowTransitionDuration = 150;
    c.SnackbarConfiguration.VisibleStateDuration = 4000;
});
// MudBlazor's own text from Strings (Mud_ keys), so a translation covers it too
builder.Services.AddTransient<MudLocalizer, AppMudLocalizer>();
// async work nobody awaits fails as an unhandled error would: logged as Critical, which shows the error bar and
// reaches ErrorReporter
builder.Services.AddSingleton(sp =>
{
    var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger<FireAndForget>();
    return new FireAndForget(e => log.LogCritical(e, "Unhandled error in work nobody awaited"));
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AppTime>();
builder.Services.AddSingleton<IndexedDb>();
builder.Services.AddSingleton<DataStore>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<Downloads>();
builder.Services.AddSingleton<SettingsService>();
// practice: the clock (work / rest, practice time), what's being practised, and what runs the clock
builder.Services.AddSingleton<SoundOutput>();
builder.Services.AddSingleton<PracticeClock>();
builder.Services.AddSingleton<PracticeSession>();
builder.Services.AddSingleton<MetronomeService>();
builder.Services.AddSingleton<MetronomePresets>();
builder.Services.AddSingleton<TimerService>();
builder.Services.AddSingleton<Shortcuts>();
builder.Services.AddSingleton<ScoreImport>();
builder.Services.AddSingleton<SessionSettler>();
builder.Services.AddSingleton<PlanRunner>();
builder.Services.AddSingleton(new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddSingleton<UpdateCheck>();
builder.Services.AddSingleton<Devices>();
builder.Services.AddSingleton<Analytics>();
// unhandled errors as an Umami event (Analytics)
builder.Services.AddSingleton<ILoggerProvider, ErrorReporter>();

var host = builder.Build();
// Services that only listen are started here, so they hear every event whatever the UI happens to inject.
// (Services subscribe to the services they depend on in their constructors, so a dependency's own handlers always run
// before its dependents': docs/architecture.md, Events.)
host.Services.GetRequiredService<Analytics>();
// loaded with the app, not at the first export: after a release, an open tab's first export would ask for a script that's gone
host.Services.GetRequiredService<Downloads>();
await host.RunAsync();
