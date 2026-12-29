using System.Runtime.InteropServices;

// The native library lies beside the assembly or where the package puts it, never in a directory of the search path.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
