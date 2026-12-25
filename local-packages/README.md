These two packages were packed from the public source of
https://github.com/megedsh/NavigationToolkit at commit dc5ccf3 (MIT license).

They are here because GitHub's NuGet feed needs a token even for public packages. To use the feed instead,
replace the `local` source in `nuget.config` with `https://nuget.pkg.github.com/megedsh/index.json`,
add your token with `dotnet nuget update source`, and set the published version in
`src/SimFeed.Engine/SimFeed.Engine.csproj`.
