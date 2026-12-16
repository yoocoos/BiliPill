using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using BiliPill.Services;

namespace BiliPill;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    protected override void OnStartup(StartupEventArgs e)
    {
        // CLI control mode: e.g. BiliPill.exe --cmd search-play "晴天 周杰伦"
        if (e.Args.Length >= 2 && (e.Args[0] == "--cmd" || e.Args[0] == "-c"))
        {
            if (!Console.IsOutputRedirected)
                AttachConsole(-1);
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            var cmdArgs = e.Args[1..];
            var exitCode = Task.Run(() => RunCliCommand(cmdArgs)).GetAwaiter().GetResult();
            Console.Out.Flush();
            Environment.Exit(exitCode);
            return;
        }

        bool createdNew;
        _singleInstanceMutex = new Mutex(true, "BiliPill_SingleInstance_Mutex_v1", out createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }

    private static async Task<int> RunCliCommand(string[] cmdArgs)
    {
        var cfg = ConfigService.Load();
        var baseUrl = $"http://127.0.0.1:{cfg.ApiPort}";
        var action = cmdArgs[0].Trim().ToLowerInvariant();
        var arg = cmdArgs.Length > 1 ? string.Join(" ", cmdArgs[1..]) : "";

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            HttpResponseMessage resp;
            if (action is "status" or "folders" or "tracks" or "schema")
            {
                resp = await http.GetAsync($"{baseUrl}/api/{action}");
            }
            else if (action == "search")
            {
                resp = await http.GetAsync($"{baseUrl}/api/search?query={Uri.EscapeDataString(arg)}");
            }
            else if (action is "search-play" or "searchplay" or "点歌")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/search-play", new { query = arg });
            }
            else if (action == "play")
            {
                object body = string.IsNullOrWhiteSpace(arg)
                    ? new { }
                    : (arg.StartsWith("http", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("BV", StringComparison.OrdinalIgnoreCase))
                        ? new { url = arg }
                        : int.TryParse(arg, out var idx)
                            ? new { index = idx }
                            : new { keyword = arg };
                resp = await PostJsonAsync(http, $"{baseUrl}/api/play", body);
            }
            else if (action == "folder")
            {
                object body = long.TryParse(arg, out var id) ? new { id } : new { name = arg };
                resp = await PostJsonAsync(http, $"{baseUrl}/api/folder", body);
            }
            else if (action == "volume")
            {
                object body = (arg.StartsWith('+') || arg.StartsWith('-')) && double.TryParse(arg, out var d)
                    ? new { delta = d }
                    : double.TryParse(arg, out var p)
                        ? new { percent = p }
                        : new { };
                resp = await PostJsonAsync(http, $"{baseUrl}/api/volume", body);
            }
            else if (action == "mode")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/mode", new { mode = arg });
            }
            else if (action is "queue-add" or "add")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/queue/add", new { items = new[] { arg }, position = "end" });
            }
            else if (action is "queue-next" or "add-next")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/queue/add", new { items = new[] { arg }, position = "next" });
            }
            else if (action is "queue-remove" or "remove")
            {
                object body = int.TryParse(arg, out var idx) ? new { index = idx } : new { keyword = arg };
                resp = await PostJsonAsync(http, $"{baseUrl}/api/queue/remove", body);
            }
            else if (action is "queue-clear" or "clear")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/queue/clear", new { });
            }
            else if (action is "pause" or "resume" or "toggle" or "next" or "prev" or "show" or "hide" or "minimize" or "quit" or "exit")
            {
                resp = await PostJsonAsync(http, $"{baseUrl}/api/{action}", new { });
            }
            else
            {
                Console.WriteLine("{\"ok\":false,\"message\":\"未知命令。支持: status, folders, tracks, search, search-play, play, folder, queue-add, queue-next, queue-remove, queue-clear, pause, resume, toggle, next, prev, volume, mode, show, hide, quit\"}");
                return 2;
            }

            var text = await resp.Content.ReadAsStringAsync();
            Console.WriteLine(text);
            return resp.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = false,
                message = $"无法连接到正在运行的 BiliPill ({baseUrl})，请确认 BiliPill 已启动：{ex.Message}"
            }));
            return 1;
        }
    }

    private static Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string url, object body)
    {
        var json = JsonSerializer.Serialize(body);
        return http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
