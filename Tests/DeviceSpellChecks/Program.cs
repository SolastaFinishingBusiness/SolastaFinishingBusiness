using System;
using System.IO;
using System.Reflection;

// Run from the repository root with the built mod DLL as the argument. Resolve the game's publicized
// metadata (the mod accesses private fields on Mono) and leave its serializer methods unpatched.
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return Execute(args);
        }
        catch (Exception error)
        {
            // Keep a failed check inside the console runner. An exception escaping Main on
            // .NET Framework invokes Windows Error Reporting and can open a desktop dialog.
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static int Execute(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Supply the path to the built mod DLL from the repository root.");
        var vanilla = args[0] == "--vanilla";
        var mod = vanilla ? null : Path.GetFullPath(args[0]);
        var managed = Path.GetFullPath("SolastaFiles/Solasta_Data/Managed");
        AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
        {
            var name = new AssemblyName(request.Name).Name;
            if (!vanilla && name == "Assembly-CSharp") return Assembly.LoadFrom(Path.GetFullPath("lib/Assembly-CSharp_public.dll"));
            if (name == "SolastaUnfinishedBusiness") return Assembly.LoadFrom(mod);
            foreach (var dir in new[] { managed, Path.Combine(managed, "UnityModManager"), "lib", vanilla ? managed : Path.GetDirectoryName(mod) })
            {
                var path = Path.Combine(dir, name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        return vanilla ? VanillaReader.Run() : Checks.Run(mod);
    }
}

namespace SolastaUnfinishedBusiness
{
    internal static class Main { internal static void Info(string message) => Console.WriteLine(message); }
}
namespace SolastaUnfinishedBusiness.Models
{
    internal enum SaveDependency { Unknown, Required, NoKnownDependency }
    internal static class CampaignRequirement { internal static bool CommandsEnabled => false; }
}
