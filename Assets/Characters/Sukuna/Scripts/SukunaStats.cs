/// <summary>
/// Sukuna-specific alias of PlayerStats (preserves existing Sukuna.prefab GUID & references).
/// </summary>
public class SukunaStats : PlayerStats
{
    public static SukunaStats Instance => Active as SukunaStats;
}
