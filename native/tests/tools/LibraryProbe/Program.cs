using LibraryProbe;

// LibraryProbe: the C# side of the cross-language library tests (M8). A console program for tests only. Every command
// prints one JSON object per line on stdout and nothing else; the tests parse those lines.
//
//   create  --root R --id ID --source FILE [--title T] [--stems N] [--samples N] [--chunk C] [--seed S]
//           [--kind file|capture] [--pinned] [--ready all|none|0,2,4|0-3] [--peaks] [--delay-ms D] [--await-go] [--keep-lock]
//   write   --root R --id ID [--seed S] [--ready ...] [--delay-ms D] [--await-go] [--keep-lock]
//   list    --root R
//   dump    --root R --id ID
//   follow  --root R --id ID [--poll-ms 50] [--timeout-s 60]
//
// --await-go prints {"event":"waiting"} and blocks until a line arrives on stdin (so a test can attach a follower first).
// --keep-lock holds the writer lock after the last write, until stdin closes (a writer that is still alive).
// Writers print {"event":"chunk","index":i} after each chunk is committed. Exit code 0 on success, 2 for bad usage, 3 on a timeout.

return await Commands.RunAsync(args);
