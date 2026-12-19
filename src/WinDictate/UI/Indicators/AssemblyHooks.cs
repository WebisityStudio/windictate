using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Restrict all first-party Win32 P/Invokes (user32, kernel32, shcore, dwmapi) to System32
// so DLL search-order hijacking from the application or current directory is not possible.
// External native dependencies (such as onnxruntime.dll) are loaded by their own assemblies.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// The Windows-only smoke tests open the real indicator windows and need the
// palettes and the test hook on IndicatorTheme.
[assembly: InternalsVisibleTo("WinDictate.UiSmoke")]
