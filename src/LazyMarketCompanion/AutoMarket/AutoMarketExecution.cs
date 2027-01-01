using System;
using System.Collections.Generic;
using System.Linq;

namespace LazyMarketCompanion.AutoMarket;

// Dalamud-free evaluator for live listing execution and per-pass feedback (0.2.4.0).
// There is no in-game dry-run gate: every planned op executes. The offline harness's
// simulation of recorded inventory states is SC4's dry-run evidence (DryRunFormat).
public static class AutoMarketExecution
{
  public record ExecutionResult(
    IReadOnlyList<ListingOp> ExecutedOps,
    string? ChatFeedback);

  public static ExecutionResult Evaluate(PlanResult plan, int executedPulls = 0, int heldUnpricedCount = 0, IReadOnlyList<string>? heldItemNames = null)
  {
    var feedback = FormatPassFeedback(plan.Ops.Count, executedPulls, heldUnpricedCount, heldItemNames);
    return new ExecutionResult(plan.Ops, feedback);
  }

  /// <summary>
  /// Per-pass chat feedback (0.2.4.0, design §12). Exactly one line when the pass executed
  /// >= 1 listing/pull op and/or held >= 1 item unpriced, naming BOTH counts and the hold
  /// reason. Null when the pass was idle (nothing executed, nothing held). Never references
  /// a dry-run mode - listing is live by default.
  /// 0.2.5.0: when held item NAMES are supplied, the line also names up to three of them plus
  /// an overflow count, so starvation is visible at the bell - not only in the plugin log.
  /// The full held set with ids goes to the plugin log (HeldSetAnnounce); the chat line stays
  /// bounded by construction.
  /// </summary>
  public static string? FormatPassFeedback(int executedListings, int executedPulls, int heldUnpriced, IReadOnlyList<string>? heldItemNames = null)
  {
    if (executedListings <= 0 && executedPulls <= 0 && heldUnpriced <= 0)
      return null;

    var pulls = executedPulls > 0 ? $" + 回收 {executedPulls} 项" : string.Empty;
    var line = $"自动上架本轮：实际上架 {executedListings} 项{pulls}；{heldUnpriced} 项因没有确认的市场价格而保持原样、暂未定价";

    if (heldUnpriced > 0 && heldItemNames is { Count: > 0 })
    {
      var shown = heldItemNames.Where(n => !string.IsNullOrWhiteSpace(n)).Take(3).ToList();
      var overflow = heldUnpriced - shown.Count;
      if (shown.Count > 0)
        line += $"；暂未定价：{string.Join("、", shown)}" + (overflow > 0 ? $" 等，另 {overflow} 项" : string.Empty);
    }

    return line;
  }
}
