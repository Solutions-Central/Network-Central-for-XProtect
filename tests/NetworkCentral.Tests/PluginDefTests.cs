using System.Xml.Linq;

namespace NetworkCentral.Tests;

public class PluginDefTests
{
    /// <summary>
    /// XProtect reads one load element with a comma-separated list of environments. Separate load elements
    /// silently load the plugin in the first environment only (version 0.9.0 shipped that way and never
    /// started in the Event Server or Management Client).
    /// </summary>
    [Fact]
    public void Plugin_def_loads_in_all_three_environments_from_one_load_element()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "NetworkCentral.slnx"))) dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("Repository root not found.");
        XDocument def = XDocument.Load(Path.Combine(dir, "src", "NetworkCentral.Plugin", "plugin.def"));

        var loads = def.Root!.Elements("load").ToList();
        Assert.Single(loads);
        var envs = loads[0].Attribute("env")!.Value.Split(',').Select(e => e.Trim()).ToList();
        Assert.Equal(new[] { "Administration", "Service", "SmartClient" }, envs.OrderBy(e => e, StringComparer.Ordinal));
        Assert.Equal("NetworkCentral.Plugin.dll", def.Root.Element("file")!.Attribute("name")!.Value);
    }
}
