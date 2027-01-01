using System.Collections.Generic;
using System.Linq;

namespace LazyMarketCompanion.AutoMarket;

/// <summary>One marketable bag stack the automatic enrollment may add to the Auto-Market list.</summary>
public readonly record struct AutoEnrollCandidate(uint ItemId, bool Hq);

/// <summary>
/// Pure decisions for automatic enrollment (Dalamud-free, compiled into the UI harness).
/// The live caller reads bag stacks and saves the config; this class only decides what may change.
/// </summary>
public static class AutoEnroll
{
  /// <summary>
  /// The threshold is a free-slot count below which enrollment runs: 10 means 9 free slots or fewer.
  /// Zero disables it; a failed bag read (negative free slots) and disabled switches never trigger.
  /// </summary>
  public static bool ShouldEnroll(bool autoMarketEnabled, bool autoRetainerMultiMode, int freeBagSlots, int threshold)
    => autoMarketEnabled && autoRetainerMultiMode && threshold > 0 && freeBagSlots >= 0 && freeBagSlots < threshold;

  /// <summary>
  /// Add only missing, unprotected (item + quality) entries, enabled with default settings. Existing
  /// entries - including disabled ones - are left exactly as they are. Returns the number added.
  /// </summary>
  public static int EnrollMissing(Configuration config, IEnumerable<AutoEnrollCandidate> candidates)
  {
    var added = 0;
    foreach (var candidate in candidates.Distinct())
    {
      if (config.IsAutoMarketProtected(candidate.ItemId))
        continue;
      if (config.GetAutoMarketItem(candidate.ItemId, candidate.Hq) != null)
        continue;

      config.AutoMarketItems.Add(new AutoMarketItem { ItemId = candidate.ItemId, HQ = candidate.Hq });
      added++;
    }
    return added;
  }
}
