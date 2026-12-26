# SolidWorks MCP

[中文](README.md) · [Tool reference](docs/Tools.md)

A local MCP stdio server for parametric parts, functional assemblies, drawings, inspections and design packaging in desktop SOLIDWORKS. It uses the Chinese GB drafting standard, first-angle projection and millimetres.

1. Use Windows x64 with [the .NET 10 x64 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), desktop SOLIDWORKS and the local GB templates. Verify the downloaded scripts, extract the full source into a writable folder and run **Install.bat**.
2. Open the selected SOLIDWORKS desktop instance under the same user and privilege level. Run **Check.bat**.
3. Configure a local stdio server in your MCP client using the generated command and argument array in **.local/mcp.json**. Preserve your existing client settings. Reload the client and call `sw_status`.
4. Ask the client to build a bushing with 40 mm outside diameter, 16 mm bore and 18 mm length, then reopen and measure it. See [examples](examples) for editable requests.

SOLIDWORKS 2024 is the hardware-tested baseline. The installer can attempt an experimental build for 2022, 2023, 2025 or 2026 with `-Experimental`. API and CAD behavior on these versions remain unverified. Toolbox automation is limited to the 2024 database schema. The standard GB sheet formats used in the examples are A4 portrait and A3 landscape.

The installer uses the locally installed API assemblies. Python is optional and unnecessary for the included scripts. The server does not open a network listener. Your MCP client receives tool results including local paths and design data. Use a dedicated workspace and review the client's data policy.

Keep **.local** private. It holds configuration, local binaries, test results and the default workspace. **Uninstall.bat** removes the generated MCP configuration only. Remove the client entry separately. Back up your models before deleting the folder.

Run **Check.bat -Offline** for a protocol check or run **tests/live.ps1 -Preview -AlsoA3** in PowerShell with an idle SOLIDWORKS session for live verification. See [compatibility](docs/Compatibility.md) and [MIT license](LICENSE).
