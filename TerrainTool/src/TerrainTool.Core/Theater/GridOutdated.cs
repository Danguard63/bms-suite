using TerrainTool.Core.Project;

namespace TerrainTool.Core.Theater;

/// <summary>Terrain data made before the last change of the theater's centre or size: on another grid, to be made again.</summary>
public static class GridOutdated
{
    /// <summary>Outdated files among the GIS outputs (Output\TB_Input) and the water maps in use (the tool's Water DEM or Terrain Builder's output).</summary>
    public static List<string> Files(TheaterProject p)
    {
        if (p.Theater.GridChangedUtc == null || p.IsInstalledTheater || string.IsNullOrWhiteSpace(p.ProjectFolder)) return new();
        // Compare: pictures of differences between the tool's water maps and Terrain Builder's, not terrain data
        string compare = Path.DirectorySeparatorChar + "Compare" + Path.DirectorySeparatorChar;
        return new[] { Path.Combine(p.ProjectFolder, "Output", "TB_Input"), p.UseToolWaterDem ? p.WaterDemOutput : p.TbOutputOrDefault }
            .Select(d => Path.GetFullPath(d)).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.raw", SearchOption.AllDirectories))
            .Where(f => !f.Contains(compare, StringComparison.OrdinalIgnoreCase) && p.Theater.OlderThanGrid(f)).ToList();
    }
}
