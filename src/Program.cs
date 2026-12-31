using System.Diagnostics;
using System.Reflection;
using UnityTimeTracker.Api;
using UnityTimeTracker.Services;
using UnityTimeTracker.Tray;

namespace UnityTimeTracker;

public static class Program
{
    private const string MutexName = @"Global\TickRate_SingleInstance_Mutex";

    [STAThread]
    public static void Main(string[] args)
    {
        bool createdNew;
        Mutex mutex;
        try
        {
            mutex = new Mutex(true, MutexName, out createdNew);
        }
        catch
        {
            // Fallback to local scope if global namespace is restricted
            mutex = new Mutex(true, @"Local\TickRate_SingleInstance_Mutex", out createdNew);
        }

        using (mutex)
        {
            if (!createdNew)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("http://localhost:5142") { UseShellExecute = true });
                }
                catch { }
                return;
            }

            var db = new DatabaseService();
            db.Initialize();

            var settings = db.GetAllSettings();
            int port = settings.Port > 0 ? settings.Port : 5142;

            if (settings.StartWithWindows)
            {
                StartupManager.SetStartWithWindows(true);
            }

            var tracking = new TrackingService(db);
            tracking.Start();

            var gamification = new GamificationService(db);
            var syncService = new SupabaseSyncService(db, tracking, gamification);
            tracking.OnLiveStatusChanged += () => _ = Task.Run(() => syncService.SyncNowAsync());
            syncService.Start();

            TrayApplicationContext? trayContext = null;
            var updateService = new UpdateService(
                beforeRestart: () =>
                {
                    tracking.StopAndFlush();
                    syncService.Stop();
                },
                requestExit: () =>
                {
                    if (trayContext != null)
                    {
                        trayContext.RequestExit();
                    }
                    else
                    {
                        Application.Exit();
                    }
                });
            updateService.Start();

            string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot))
            {
                string devWwwroot = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                if (Directory.Exists(devWwwroot))
                {
                    wwwroot = devWwwroot;
                }
            }

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                WebRootPath = Directory.Exists(wwwroot) ? wwwroot : null
            });

            builder.Logging.ClearProviders();

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.ListenLocalhost(port);
                options.Limits.MaxConcurrentConnections = 32;
                options.Limits.MaxConcurrentUpgradedConnections = 16;
            });

            builder.Services.AddCors(options =>
            {
                options.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
            });

            var app = builder.Build();
            app.UseCors();

            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                    ctx.Response.Headers["Pragma"] = "no-cache";
                }
                await next();
            });

            bool hasDiskWwwroot = Directory.Exists(wwwroot);
            if (hasDiskWwwroot)
            {
                var noCacheStaticOptions = new StaticFileOptions
                {
                    OnPrepareResponse = ctx =>
                    {
                        ctx.Context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                        ctx.Context.Response.Headers["Pragma"] = "no-cache";
                        ctx.Context.Response.Headers["Expires"] = "0";
                    }
                };
                app.UseDefaultFiles();
                app.UseStaticFiles(noCacheStaticOptions);
            }

            ApiEndpoints.Map(app, db, tracking, gamification, syncService, updateService);

            var asm = Assembly.GetExecutingAssembly();
            app.MapGet("/", async (HttpContext ctx) => await ServeEmbeddedAsset(ctx, asm, "index.html", "text/html; charset=utf-8"));
            app.MapGet("/index.html", async (HttpContext ctx) => await ServeEmbeddedAsset(ctx, asm, "index.html", "text/html; charset=utf-8"));
            app.MapGet("/styles.css", async (HttpContext ctx) => await ServeEmbeddedAsset(ctx, asm, "styles.css", "text/css; charset=utf-8"));
            app.MapGet("/app.js", async (HttpContext ctx) => await ServeEmbeddedAsset(ctx, asm, "app.js", "application/javascript; charset=utf-8"));
            app.MapFallback(async (HttpContext ctx) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }
                await ServeEmbeddedAsset(ctx, asm, "index.html", "text/html; charset=utf-8");
            });

            try
            {
                app.StartAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Failed to start internal web server on port {port}: {ex.Message}",
                    "TickRate Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            ApplicationConfiguration.Initialize();
            trayContext = new TrayApplicationContext(tracking, db, syncService, app);
            Application.Run(trayContext);

            updateService.Stop();
            tracking.StopAndFlush();
            syncService.Stop();
            try
            {
                app.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                app.DisposeAsync().GetAwaiter().GetResult();
            }
            catch { }
        }
    }

    private static async Task ServeEmbeddedAsset(HttpContext ctx, Assembly asm, string fileName, string contentType)
    {
        ctx.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        ctx.Response.Headers["Pragma"] = "no-cache";
        ctx.Response.Headers["Expires"] = "0";

        string resourceName = $"UnityTimeTracker.wwwroot.{fileName}";
        using var stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            ctx.Response.StatusCode = 404;
            return;
        }

        ctx.Response.ContentType = contentType;
        await stream.CopyToAsync(ctx.Response.Body);
    }
}
