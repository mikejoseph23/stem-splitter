// Core tests check a few internal rules directly (clean-up races, file replacing, decode fitting).
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StemSplitter.Core.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StemSplitter.Hosting.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("LibraryProbe")] // the test program that is killed in the middle of a move
