# Windows WebView2 hosts

This folder contains two separate .NET 10 WPF executable projects. Both host the same React product UI as the browser build. They do not implement business services and cannot access real device SDKs.

## Direct commands from the repository root

```powershell
npm run build --workspace @autotest/engineering
dotnet run --project hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj -c Release

npm run build --workspace @autotest/production
dotnet run --project hosts/windows/AutoTest.Production/AutoTest.Production.csproj -c Release
```

The root `Start-Engineering.cmd` and `Start-Production.cmd` perform the matching web build and launch one host. Each process uses its own WebView2 user-data folder under `%LOCALAPPDATA%\AutoTest\UI-Rebuild\engineering` or `production` and maps only its copied static assets to `https://autotest.local/`. The shared host class owns window/WebView lifecycle only.

Build requirements are .NET 10 SDK and the evergreen WebView2 Runtime. The UI bundle must be built before the host project so it can be copied into its output directory. Windows launch verification is tracked separately from browser E2E.
