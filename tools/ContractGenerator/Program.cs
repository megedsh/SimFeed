// Writes the TypeScript types from the C# contracts, so that the two can never differ.
// Run from anywhere: dotnet run --project tools/ContractGenerator
using SimFeed.Tools;

var folder = new DirectoryInfo(AppContext.BaseDirectory);
while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "SimFeed.sln"))) folder = folder.Parent;
var target = args.FirstOrDefault() ?? Path.Combine(folder?.FullName ?? ".", "clients/typescript/src/contracts.ts");
File.WriteAllText(target, TypeScriptWriter.Write());
Console.WriteLine($"Wrote {target}");
