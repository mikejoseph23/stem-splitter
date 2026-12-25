#pragma warning disable xUnit1051 // short tests: responsiveness to a cancelled test run is not worth a token on every call
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using StemSplitter.Tests;

namespace StemSplitter.Hosting.Tests.Api;

/// <summary>
/// A real web page in a real Chrome, headless and with a throwaway profile, that tries everything a page can against the
/// API's port. It must learn nothing and cause nothing. Skipped where Chrome isn't installed.
/// </summary>
[Slow]
public class LocalApiBrowserTests
{
    private const string Chrome = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";

    [Fact]
    public async Task A_web_page_gets_no_byte_and_no_call_through()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && File.Exists(Chrome), "needs a Mac with Chrome");
        await using var rig = ApiRig.Started();
        int identified = 0;
        var allow = rig.Identify;
        rig.Identify = () => { Interlocked.Increment(ref identified); return allow(); }; // the preface alone has to stop it
        string page = """
            <!doctype html><iframe name="f"></iframe>
            <form id="form" method="post" enctype="text/plain" target="f" action="http://127.0.0.1:API_PORT/"><textarea name="x"></textarea></form>
            <script>
            const lines = 'stem-splitter-api 1\n{"jsonrpc":"2.0","id":1,"method":"hello","params":{"api":1}}\n{"jsonrpc":"2.0","id":2,"method":"split","params":{"song":"9121de8acf83f7a9-htdemucs"}}\n';
            const at = '127.0.0.1:API_PORT';
            const attempt = (name, p) => p.then(r => name + ':GOT ' + r, e => name + ':failed');
            const socket = new Promise((ok, no) => { const w = new WebSocket('ws://' + at); w.onopen = () => { w.send(lines); ok('open'); }; w.onmessage = m => ok(m.data); w.onerror = no; });
            document.querySelector('textarea').value = lines;
            Promise.all([
              attempt('get', fetch('http://' + at + '/').then(r => r.text())),
              attempt('opaque', fetch('http://' + at + '/', { method: 'POST', mode: 'no-cors', body: lines }).then(r => r.type)),
              attempt('preflight', fetch('http://' + at + '/', { method: 'PUT', headers: { 'X-A': 'b' }, body: lines }).then(r => r.text())),
              attempt('websocket', socket),
            ]).then(r => { document.getElementById('form').submit(); setTimeout(() => fetch('/result', { method: 'POST', body: r.join(' ') }), 1000); });
            </script>
            """.Replace("API_PORT", rig.Port.ToString(), StringComparison.Ordinal);

        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        var result = Serve(web, page);
        string profile = Path.Combine(rig.Temp, "chrome");
        var info = new ProcessStartInfo(Chrome) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "--headless=new", "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--use-mock-keychain", "--password-store=basic", "--mute-audio", "--user-data-dir=" + profile, $"http://127.0.0.1:{((IPEndPoint)web.LocalEndpoint).Port}/" }) info.ArgumentList.Add(a);
        using var chrome = Process.Start(info)!;
        chrome.BeginErrorReadLine();
        chrome.BeginOutputReadLine();
        try
        {
            Assert.Equal("get:failed opaque:failed preflight:failed websocket:failed", await result.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        finally
        {
            chrome.Kill(entireProcessTree: true);
            await chrome.WaitForExitAsync();
        }
        Assert.True(identified >= 4, $"only {identified} connections arrived, so the page proved nothing");
        Assert.Empty(rig.Songs.Calls);
        Assert.Equal(0, rig.Prompt.Asked);
        await ApiRig.Until(() => rig.Server.ConnectionCount == 0, "every connection is gone");
        await Task.Delay(500); // Chrome's last helper lets go of the profile
    }

    /// <summary>The page's own web server: the page, and the place it reports to.</summary>
    private static async Task<string> Serve(TcpListener web, string page)
    {
        while (true)
        {
            using var client = await web.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[65536];
            string request = string.Empty;
            while (true)
            {
                int n = await stream.ReadAsync(buffer);
                if (n == 0) break;
                request += Encoding.UTF8.GetString(buffer, 0, n);
                int head = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (head < 0) continue;
                var length = System.Text.RegularExpressions.Regex.Match(request, @"Content-Length: (\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!length.Success || request.Length >= head + 4 + int.Parse(length.Groups[1].Value)) break;
            }
            bool report = request.StartsWith("POST /result", StringComparison.Ordinal);
            string body = request.StartsWith("GET / ", StringComparison.Ordinal) ? page : string.Empty;
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"));
            if (report) return request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        }
    }
}
