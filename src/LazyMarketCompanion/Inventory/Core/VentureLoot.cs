using System;
using System.Collections.Generic;
using System.Linq;
using LazyMarketCompanion.AutoMarket;

namespace LazyMarketCompanion.Inventory;

// Dalamud-free. Everything in this file is exercised by tests/LazyMarketCompanion.Harness (Inventory cases).
//
// VENTURE LOOT - the definition (the most conservative one that still covers the measured gap: ~28 random
// Quick Exploration rewards a day landing in retainers with nothing sorting them):
//
//   A stack in one retainer's own inventory pages (RetainerPage1-7; never the crystals page, never the
//   market) whose item AND quality appear in AutoRetainer's venture log for THAT retainer as a Quick
//   Exploration reward (venture 395) within the look-back window (default 30 days), and where the retainer
//   holds NO MORE of that item+quality than those records delivered in the window.
//
// The quantity cap is what makes the definition safe for stackable items: a material the player entrusted
// by hand and that also came from a venture is "mixed" stock, is shown as not-venture-loot, and is never
// sorted. No venture log (AutoRetainer absent, or its "Record Venture Statistics" off) means nothing is
// venture loot - the tab says why.
//
// BUCKETS, after the rails. The rails come first and win: a railed stack is KEEP whatever else is true.
//   Rails (KEEP, with the reason): collectable; ANY LMC Auto-Market entry for the item (either quality -
//   market stock is never sorted); AutoRetainer config unreadable; named by ANY AutoRetainer entrust plan
//   (item list or ItemUICategory, assigned or not); a "duplicates" plan on this retainer while the bags hold
//   a copy; the AutoRetainer protect list; referenced by a gearset; unique / untradable / rare (blue or
//   better) unless the player opted that item in; HQ unless the HQ setting is on; sheet miss.
//   Then the STRICT GREY RULE (decided 2026-09-21): a MARKETABLE item (the grey-marker set - it can go on
//   the market board and is not on the Auto-Market list) is always KEEP, whatever its price or the value
//   gate says. Market stock is never vendored and never bucketed; a person decides what happens to it.
//   Buckets for what is left (unmarketable stock only):
//     GC DELIVERY - green (uncommon) equippable gear: expert-delivery fodder. PREVIEW ONLY in v1
//                   (AutoDuty / AutoRetainer deliver it from the bags).
//     DESYNTH     - desynthesizable. PREVIEW ONLY in v1 (PandorasBox / AutoRetainer desynthesis).
//     KEEP        - everything else, with the reason.
//     VENDOR      - the bucket, its button and its sell path (AutoMarketService.ExecuteVendor) remain, but
//                   no stack reaches it: grey stock is never vendored, and unmarketable stock cannot be priced.
//   An unmarketable item is never VENDOR: the gate cannot price it, and v1 never vendors what the gate
//   cannot judge.

/// <summary>One occupied retainer-page slot. Container is the game InventoryType value (RetainerPage1-7 = 10000-10006).</summary>
public sealed record RetainerStack(int Container, int Slot, uint ItemId, bool Hq, int Quantity, bool Collectable);

public enum LootBucket { Vendor, GcDelivery, Desynth, Keep }

/// <param name="LookbackDays">Venture records older than this do not count (clamped 1..365).</param>
/// <param name="AllowHq">Sort HQ venture loot too (default off: HQ is kept).</param>
/// <param name="OptIns">Item ids the player explicitly allowed past the unique / untradable / rare rail.</param>
/// <param name="Gate">The Auto-Market value gate (enabled, threshold, freshness) - the same one listing uses.</param>
/// <param name="QuotesFetchedUnixMs">When the quotes in the input were fetched (0 = never).</param>
/// <param name="QuoteMaxAgeMs">Older fetches never make a stack actionable (prices must be re-checked).</param>
public sealed record LootOptions(
  int LookbackDays,
  bool AllowHq,
  IReadOnlySet<uint> OptIns,
  GateOptions Gate,
  bool PreferHq,
  long NowUnixMs,
  long QuotesFetchedUnixMs,
  long QuoteMaxAgeMs);

/// <param name="Records">This retainer's AutoRetainer venture records (another retainer's never count).</param>
/// <param name="BagItemIds">Item ids in the player's bags right now (for AutoRetainer's duplicates rule).</param>
public sealed record LootInput(
  string RetainerName,
  IReadOnlyList<RetainerStack> Stacks,
  IReadOnlyList<VentureRecord> Records,
  Func<uint, ItemFacts?> FactsOf,
  IReadOnlyList<AmEntry> AutoMarket,
  ArSnapshot Ar,
  IReadOnlySet<uint> GearsetItems,
  IReadOnlySet<uint> BagItemIds,
  IReadOnlyDictionary<uint, ItemQuote>? Quotes);

/// <param name="Actionable">Only VENDOR rows can be; true = the live button may sell this stack.</param>
/// <param name="OptInRail">"unique" / "untradable" / "rare" when the only thing keeping it is the opt-in rail.</param>
public sealed record LootRow(RetainerStack Stack, LootBucket Bucket, string Reason, bool Actionable, long EstGil, string? OptInRail, uint Delivered, bool IsLoot);

public sealed record LootPlan(IReadOnlyList<LootRow> Rows, IReadOnlyList<string> Notes)
{
  public int Count(LootBucket b) => Rows.Count(r => r.IsLoot && r.Bucket == b);
}

public static class VentureLoot
{
  public static bool IsRetainerPage(int container) => container is >= 10000 and <= 10006;

  public static LootPlan Classify(LootInput input, LootOptions opt)
  {
    var rows = new List<LootRow>();
    var notes = new List<string>();

    if (!input.Ar.Available)
      notes.Add($"AutoRetainer：{input.Ar.Status}。无法检查寄存计划，因此不会整理任何物品。");
    else if (!input.Ar.RecordStats)
      notes.Add("AutoRetainer 的“记录探险统计”已关闭：不会记录新的探险奖励，因此无法识别新的战利品。");
    if (input.Records.Count == 0)
      notes.Add("AutoRetainer 中没有该雇员的探险日志——这里没有探险战利品。");

    var lookbackDays = Math.Clamp(opt.LookbackDays, 1, 365);
    var windowStartSec = opt.NowUnixMs / 1000 - lookbackDays * 86_400L;
    var nowSec = opt.NowUnixMs / 1000;

    var delivered = new Dictionary<(uint, bool), uint>();
    foreach (var r in input.Records)
    {
      if (r.VentureId != ArVentureStats.QuickExplorationVentureId)
        continue;
      if (r.UnixSeconds < windowStartSec || r.UnixSeconds > nowSec + 3_600)
        continue;
      var key = (r.ItemId, r.Hq);
      delivered[key] = (delivered.TryGetValue(key, out var d) ? d : 0u) + r.Amount;
    }

    var pages = input.Stacks.Where(s => IsRetainerPage(s.Container) && s.ItemId != 0 && s.Quantity > 0).ToList();
    var held = new Dictionary<(uint, bool), long>();
    foreach (var s in pages)
    {
      var key = (s.ItemId, s.Hq);
      held[key] = (held.TryGetValue(key, out var h) ? h : 0L) + s.Quantity;
    }

    foreach (var s in pages.OrderBy(p => p.Container).ThenBy(p => p.Slot))
    {
      if (!delivered.TryGetValue((s.ItemId, s.Hq), out var got) || got == 0)
        continue; // not venture loot - not shown at all

      var holds = held[(s.ItemId, s.Hq)];
      if (holds > got)
      {
        rows.Add(new LootRow(s, LootBucket.Keep,
          $"不是探险战利品：该雇员持有 {holds} 个，而快速探索在 {lookbackDays} 天内只送来 {got} 个（混有库存）",
          false, 0, null, got, false));
        continue;
      }

      rows.Add(ClassifyOne(input, opt, s, got, holds));
    }

    return new LootPlan(rows, notes);
  }

  private static LootRow ClassifyOne(LootInput input, LootOptions opt, RetainerStack s, uint got, long holds)
  {
    LootRow Keep(string reason, string? optIn = null) => new(s, LootBucket.Keep, reason, false, 0, optIn, got, true);

    var facts = input.FactsOf(s.ItemId);
    if (facts == null)
      return Keep("在游戏数据中找不到该物品");
    if (s.Collectable)
      return Keep("收藏品");
    if (input.AutoMarket.Any(e => e.ItemId == s.ItemId))
      return Keep("在 LMC 自动上架清单中——可上架库存绝不会被整理");
    if (!input.Ar.Available)
      return Keep("无法读取 AutoRetainer 配置——无法检查寄存计划");
    if (input.Ar.AnyPlanNames(s.ItemId, facts.UiCategory))
      return Keep("已列入 AutoRetainer 寄存计划");
    var plan = input.Ar.PlanFor(input.RetainerName);
    if (plan is { Duplicates: true } && input.BagItemIds.Contains(s.ItemId))
      return Keep($"AutoRetainer 会把重复物品寄存给 {input.RetainerName}，且背包中还有一件相同的物品");
    if (input.Ar.Im.Protect.Contains(s.ItemId))
      return Keep("在 AutoRetainer 保护清单中");
    if (input.GearsetItems.Contains(s.ItemId))
      return Keep("属于套装");
    if (!opt.OptIns.Contains(s.ItemId))
    {
      if (facts.Unique)
        return Keep("唯一——只有按物品单独放行后才会整理", "unique");
      if (facts.Untradable)
        return Keep("不可交易——只有按物品单独放行后才会整理", "untradable");
      if (facts.Rare)
        return Keep("稀有（蓝色或更高）——只有按物品单独放行后才会整理", "rare");
    }
    if (s.Hq && !opt.AllowHq)
      return Keep("HQ——除非开启“整理 HQ 探险战利品”，否则一律保留");

    // STRICT GREY RULE (decided 2026-09-21): marketable stock that is not on the Auto-Market list - the grey
    // marker - is NEVER vendored and never bucketed, whatever its price or the value gate says. Only a person
    // decides what happens to market stock (list it, enrol it, or sell it by hand). Pinned by harness group I12.
    if (facts.Marketable)
      return Keep(GreyReason);

    // Only unmarketable stock reaches the buckets. It can never be priced, so it is never VENDOR either:
    // the VENDOR bucket, its button and its sell path stay in place but no stack reaches them.
    if (facts.Equippable && facts.Rarity == 2)
      return new LootRow(s, LootBucket.GcDelivery,
        "绿色装备：可交给大国防联军专家交付（AutoDuty / AutoRetainer 会从背包交付；LMC 不代为交付）",
        false, 0, null, got, true);

    if (facts.Desynth > 0)
      return new LootRow(s, LootBucket.Desynth,
        "可精制（PandorasBox 全部精制 / AutoRetainer 精制会从背包处理；LMC 不代为精制）",
        false, 0, null, got, true);

    return Keep("无法在市场上架；价值门槛无法定价的物品绝不会出售给 NPC");
  }

  /// <summary>Why a grey-marker (marketable, not enrolled) stack is kept.</summary>
  public const string GreyReason = "可上架——绝不会出售给 NPC（灰色标记：可上架、加入自动上架，或手动出售）";

  /// <summary>
  /// The live VENDOR button's ops: actionable VENDOR rows only, and only for real retainer-page slots
  /// (the container check VendorOp itself enforces is repeated here so a planner bug can never produce one).
  /// </summary>
  public static List<VendorOp> VendorOps(LootPlan plan)
  {
    var ops = new List<VendorOp>();
    foreach (var r in plan.Rows)
    {
      if (!r.IsLoot || r.Bucket != LootBucket.Vendor || !r.Actionable || !IsRetainerPage(r.Stack.Container))
        continue;
      var op = new VendorOp(r.Stack.Container, r.Stack.Slot, r.Stack.ItemId, r.Stack.Hq, r.Stack.Quantity, r.EstGil);
      if (op.HasKnownContainer)
        ops.Add(op);
    }
    return ops;
  }
}
