using WindowsHandsOn;

// PlayMusicOnline: a stand-in for a development build of Play Music Online, for the hands-on test on Windows.
//
//   PlayMusicOnline [--wait SECONDS] [--no-pause]   asks Stem Splitter for permission and says in plain words what comes back
//   PlayMusicOnline make <folder> <model file>      makes the test's data folder: songs that are already split, settings, model

if (args is ["make", var folder, var model]) return MadeUpData.Make(folder, model);

int wait = 8;
if (Array.IndexOf(args, "--wait") is >= 0 and var at && at + 1 < args.Length) wait = int.Parse(args[at + 1]);
int code = await new Asking().RunAsync(wait);
if (!args.Contains("--no-pause"))
{
    while (Console.KeyAvailable) Console.ReadKey(intercept: true); // keys pressed earlier were meant for something else
    Console.WriteLine();
    Console.WriteLine("Press any key to close this window.");
    Console.ReadKey(intercept: true);
}
return code;
