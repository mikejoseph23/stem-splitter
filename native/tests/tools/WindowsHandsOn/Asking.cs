using System.Diagnostics;
using System.Text.Json;

namespace WindowsHandsOn;

/// <summary>Asks for permission the way Play Music Online does, and says what happens. The word in brackets is what the API sent.</summary>
internal sealed class Asking
{
    private static readonly TimeSpan RestartPatience = TimeSpan.FromSeconds(30);
    private string? _told;

    /// <summary>0: allowed and working. 1: not allowed. 2: something didn't work.</summary>
    public async Task<int> RunAsync(int wait)
    {
        Console.WriteLine("This window stands in for Play Music Online.");
        Console.WriteLine();
        for (int left = wait; left > 0; left--)
        {
            Console.Write($"\rIt asks Stem Splitter for permission in {left} seconds. Put another window in front now.  ");
            await Task.Delay(1000);
        }
        if (wait > 0) Console.WriteLine();

        ApiClient? client = null;
        try
        {
            if (await ApiClient.ConnectAsync(TimeSpan.FromSeconds(3)) is not { } first)
            {
                Say("Stem Splitter isn't running. Start it with file 1 and run this again.");
                return 2;
            }
            client = first.Client;
            string before = Approval(first.Hello);
            Say(before switch
            {
                "allowed" => "Stem Splitter answers. This program is allowed already.",
                "denied" => "Stem Splitter answers. Last time you chose Don't allow.",
                _ => "Stem Splitter answers. This program isn't allowed yet.",
            }, before);

            Say("Asking now. If Stem Splitter shows a question, answer it there. You have one minute.");
            string answer = Approval(await client.CallAsync("approve"));
            if (answer != "allowed")
            {
                Say(answer == "denied" ? "You chose Don't allow." : "Nobody answered, so nothing is allowed.", answer);
                string? refused = Reason(await client.CallAsync("status"));
                Say(refused == "not_approved" ? "A second try without permission was refused, as it should be." : "WRONG: a second try without permission was not refused. Please write this down.", refused ?? "no error");
                return 1;
            }
            Say("This program is allowed.", answer);
            return await FollowAsync(client, c => client = c);
        }
        catch (ClosedException)
        {
            Say("Stem Splitter closed the connection without an answer. Please write this down.");
            return 2;
        }
        finally { client?.Dispose(); }
    }

    /// <summary>Asks how things are every 2 seconds, through the restart, until a song could be split.</summary>
    private async Task<int> FollowAsync(ApiClient client, Action<ApiClient> use)
    {
        while (true)
        {
            try
            {
                var status = await client.CallAsync("status");
                if (Reason(status) is { } reason) Explain(reason);
                else if (status.GetProperty("result").GetProperty("ready").GetBoolean()) return await AskForSongAsync(client);
                else Explain(status.GetProperty("result").GetProperty("reason").GetString()!);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            catch (ClosedException)
            {
                Say("Stem Splitter closed the connection. It should come back by itself now.");
                client.Dispose();
                var waited = Stopwatch.StartNew();
                (ApiClient Client, JsonElement Hello)? again = null;
                while (again is null && waited.Elapsed < RestartPatience)
                {
                    try { again = await ApiClient.ConnectAsync(TimeSpan.FromSeconds(1)); }
                    catch (ClosedException) { await Task.Delay(200); }
                }
                if (again is null)
                {
                    Say("Stem Splitter didn't come back within 30 seconds. Please write this down.");
                    return 2;
                }
                use(client = again.Value.Client);
                string now = Approval(again.Value.Hello);
                Say($"Stem Splitter is back after {waited.Elapsed.TotalSeconds:0.0} seconds. " + (now == "allowed" ? "This program is still allowed." : "WRONG: this program isn't allowed any more. Please write this down."), now);
                _told = null;
            }
        }
    }

    /// <summary>One song of the shared folder: it is split already, so the answer is "done".</summary>
    private static async Task<int> AskForSongAsync(ApiClient client)
    {
        string songs = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "Shared Song Library", "songs");
        string? song = null;
        for (int look = 0; look < 20 && song is null; look++) // the songs move one after the other
        {
            if (look > 0) await Task.Delay(500);
            if (Directory.Exists(songs)) song = Directory.GetDirectories(songs).Select(Path.GetFileName).Where(n => !n!.StartsWith('.') && !n.StartsWith("live", StringComparison.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault();
        }
        if (song is null)
        {
            Say("Stem Splitter is ready, but there is no song in the shared folder. Please write this down.");
            return 2;
        }
        var answer = await client.CallAsync("split", new { song });
        string says = Reason(answer) ?? answer.GetProperty("result").GetProperty("state").GetString()!;
        Say(says == "done" ? "Everything works: this program can use the songs in the shared folder." : "Stem Splitter answered something unexpected about a song. Please write this down.", says);
        return says == "done" ? 0 : 2;
    }

    private void Explain(string reason)
    {
        if (reason == _told) return;
        _told = reason;
        Say(reason switch
        {
            "library_moving" => "Stem Splitter will restart to move the songs, as soon as nothing is playing.",
            "starting" => "Stem Splitter is still starting.",
            "sharing_off" => "This program is allowed, but the songs aren't shared.",
            "live_busy" => "Stem Splitter is busy with live audio.",
            "model_missing" => "Stem Splitter isn't set up completely. Please write this down.",
            _ => "Stem Splitter isn't ready.",
        }, reason);
    }

    private static string Approval(JsonElement answer) =>
        answer.TryGetProperty("result", out var result) ? result.GetProperty("approval").GetString()! : Reason(answer) ?? "?";

    private static string? Reason(JsonElement answer) =>
        answer.TryGetProperty("error", out var error) ? error.GetProperty("data").GetProperty("reason").GetString() : null;

    private static void Say(string text, string? word = null) =>
        Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}{(word is null ? "" : $" [{word}]")}");
}
