using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

using MegaCrit.Sts2.Core.AutoSlay.Scenarios;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;

using Shouldly;

using VanillaPlusUI.Driver;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Checks what the test driver needs before it can start a scenario.
/// </summary>
public sealed class DriverTests
{
    /// <summary>
    ///     In co-op only the host has the mod, so every class of the driver must load without it.
    /// </summary>
    [GameFact]
    public void TheDriverLoadsWithoutTheMod()
    {
        Assembly driver = new WithoutTheMod().LoadFromAssemblyPath(typeof(DriverEntry).Assembly.Location);

        _ = Should.NotThrow(driver.GetTypes);
    }

    [GameFact]
    public void TheGameCanReadEveryScenario()
    {
        List<AbstractConsoleCmd> commands = AbstractConsoleCmdSubtypes
            .All.Concat(typeof(DriverEntry).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AbstractConsoleCmd))))
            .Where(t => !t.IsAbstract)
            .Select(t => (AbstractConsoleCmd)Activator.CreateInstance(t)!)
            .ToList();
        HashSet<string> names = commands.Select(c => c.CmdName).ToHashSet();
        HashSet<string> local = commands.Where(c => !c.IsNetworked).Select(c => c.CmdName).ToHashSet();

        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "scenarios")))
        {
            _ = ScenarioScript
                .Parse(File.ReadLines(file), names, local)
                .ShouldBeOfType<ScenarioParseResult.Success>(Path.GetFileName(file));
        }
    }

    private sealed class WithoutTheMod() : AssemblyLoadContext("Without the mod")
    {
        protected override Assembly? Load(AssemblyName name)
        {
            return name.Name!.StartsWith("VanillaPlusUI", StringComparison.Ordinal)
                ? throw new FileNotFoundException(name.Name)
                : null;
        }
    }
}
