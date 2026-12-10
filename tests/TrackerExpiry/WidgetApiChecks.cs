using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using JTeamsNotify.Companion;

internal static class WidgetApiChecks
{
    public static async Task RunAsync()
    {
        CheckCredentialStorage();
        using var monitor = new AccessibilityMonitor();
        using var tracker = new TeamsActivityTracker(monitor);
        var firstKey = new string('A', 64);
        var nextKey = new string('B', 64);
        using var server = new WidgetApiServer(tracker, firstKey, port: 0);
        server.Start();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{server.ListeningPort}"),
            Timeout = TimeSpan.FromSeconds(5),
        };
        monitor.Emit(new AccessibilityEventItem(
            DateTimeOffset.Now, "Live region changed", "Teams", 1,
            "Text", "card-title-private", "Private Teams preview"));

        foreach (var (method, path) in new[]
        {
            ("GET", "/api/notifications"),
            ("GET", "/api/notifications/events"),
            ("POST", "/api/notifications/clear"),
            ("POST", "/api/notifications/card-title-private/dismiss"),
        })
        {
            using var request = Request(method, path);
            using var response = await http.SendAsync(request);
            Require(response.StatusCode == HttpStatusCode.Unauthorized, $"Unauthenticated {path} was accepted.");
            Require(!(await response.Content.ReadAsStringAsync()).Contains("Private Teams preview"),
                "Unauthorized response leaked a notification.");
        }
        Require(tracker.GetSnapshot().Count == 1, "Unauthorized mutation changed notifications.");

        using (var request = Request("GET", "/api/notifications", nextKey))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.Unauthorized, "Wrong key was accepted.");
        }

        using (var request = Request("GET", "/api/notifications", firstKey, "https://attacker.example"))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.Forbidden, "Untrusted origin was accepted.");
            Require(!response.Headers.Contains("Access-Control-Allow-Origin"), "Untrusted origin received CORS access.");
        }

        using (var request = Request("GET", "/api/notifications", firstKey))
        {
            request.Headers.Host = $"attacker.example:{server.ListeningPort}";
            using var response = await http.SendAsync(request);
            Require(response.StatusCode == HttpStatusCode.BadRequest, "DNS-rebinding Host was accepted.");
        }

        foreach (var origin in new[] { "null", "file://" })
        {
            using var request = Request("OPTIONS", "/api/notifications", origin: origin);
            request.Headers.Add("Access-Control-Request-Method", "GET");
            request.Headers.Add("Access-Control-Request-Headers", "authorization");
            using var response = await http.SendAsync(request);
            Require(response.StatusCode == HttpStatusCode.NoContent, "Widget preflight failed.");
            Require((await response.Content.ReadAsByteArrayAsync()).Length == 0, "Preflight returned data.");
            Require(response.Headers.GetValues("Access-Control-Allow-Origin").Single() == origin,
                "Preflight did not allow the exact file widget origin.");
        }

        foreach (var origin in new[] { "null", "file://" })
        {
            using var request = Request("GET", "/api/notifications", firstKey, origin);
            using var response = await http.SendAsync(request);
            Require(response.IsSuccessStatusCode, "Paired widget could not read notifications.");
            Require((await response.Content.ReadAsStringAsync()).Contains("Private Teams preview"),
                "Paired snapshot lost notification text.");
            Require(response.Headers.GetValues("Access-Control-Allow-Origin").Single() == origin,
                "File widget CORS is not restricted.");
            Require(response.Headers.CacheControl?.NoStore == true, "Sensitive response can be cached.");
        }

        using (var request = Request("GET", "/api/notifications", origin: "file://"))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.Unauthorized,
                "Qt file origin bypassed pairing authentication.");
        }

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, server.ListeningPort);
            var duplicate = Encoding.ASCII.GetBytes(
                $"GET /api/notifications HTTP/1.1\r\nHost: 127.0.0.1:{server.ListeningPort}\r\n"
                + $"Authorization: Bearer {firstKey}\r\nAuthorization: Bearer {nextKey}\r\n\r\n");
            await client.GetStream().WriteAsync(duplicate);
            using var reader = new StreamReader(client.GetStream());
            Require((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))?.Contains("400") == true,
                "Duplicate authentication headers were accepted.");
        }

        using (var request = Request("GET", "/api/notifications/events", firstKey, "file://"))
        using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
        {
            Require(response.IsSuccessStatusCode, "Authenticated event stream failed.");
            Require(response.Headers.GetValues("Access-Control-Allow-Origin").Single() == "file://",
                "Qt event stream did not receive the exact allowed origin.");
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            Require((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))?.Contains("Private Teams preview") == true,
                "Event stream lost the initial snapshot.");
            await reader.ReadLineAsync();
            server.ReplacePairingKey(nextKey);
            Require(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) is null,
                "Key rotation did not disconnect the existing stream.");
        }

        using (var request = Request("GET", "/api/notifications", firstKey))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.Unauthorized, "Revoked key still works.");
        }
        using (var request = Request("POST", "/api/notifications/card-title-private/dismiss", nextKey))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.NoContent, "Dismiss with the new key failed.");
            Require(tracker.GetSnapshot().Count == 0, "Authenticated dismiss did not remove the record.");
        }
        monitor.Emit(new AccessibilityEventItem(
            DateTimeOffset.Now, "Live region changed", "Teams", 1,
            "Text", "card-title-clear", "Clear me"));
        using (var request = Request("POST", "/api/notifications/clear", nextKey))
        using (var response = await http.SendAsync(request))
        {
            Require(response.StatusCode == HttpStatusCode.NoContent && tracker.GetSnapshot().Count == 0,
                "Authenticated clear failed.");
        }
        Console.WriteLine("PASS: API authentication, CORS, Host checks, mutations, streaming and key revocation.");
    }

    private static HttpRequestMessage Request(string method, string path, string? key = null, string origin = "null")
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("Origin", origin);
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return request;
    }

    private static void CheckCredentialStorage()
    {
        var target = $"JTeamsNotify.SecurityTest.{Guid.NewGuid():N}";
        try
        {
            var store = new WidgetPairingKey(target);
            var first = store.LoadOrCreate();
            Require(first.Length == 64 && first.All(Uri.IsHexDigit), "Generated key is invalid.");
            Require(new WidgetPairingKey(target).LoadOrCreate() == first, "Credential did not survive reloading.");
            var next = store.Regenerate();
            Require(next != first && new WidgetPairingKey(target).LoadOrCreate() == next,
                "Credential regeneration was not persisted.");
        }
        finally
        {
            if (!CredDelete(target, 1, 0))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 1168) throw new Win32Exception(error);
            }
        }
        Console.WriteLine("PASS: Credential Manager persistence and rotation (isolated test credential removed).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);
}
