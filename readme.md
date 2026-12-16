# Occlude Solver

<https://store.steampowered.com/app/3547010/Occlude/>

Command-line solver and seed tools for Occlude solitaire. It can solve saved or custom game states and watch the active save for hints. The game has a list of 1677 approved seeds that this tool helps to discover. There is a relevant blog post: <https://store.steampowered.com/news/app/3547010/view/666113645632029152>

You need the .NET 11 SDK to build the project.

You need the game DLLs in order to compile and run this project, as they are used for reading the game save.

By default the project expects Occlude to be installed under `D:\Steam` and reads game DLLs from `$(SteamBase)\steamapps\common\Occlude\Occlude_Data\Managed`. If your Steam library is elsewhere, change the `SteamBase` property in `OccludeSolver.csproj`, or override it when building:

```powershell
dotnet build .\OccludeSolver.csproj /p:SteamBase="C:\Program Files (x86)\Steam"
```
