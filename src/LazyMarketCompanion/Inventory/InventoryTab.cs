using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lalalazy.Telemetry;
using LalaUiKit;
using LazyMarketCompanion.AutoMarket;
using LazyMarketCompanion.Windows;

namespace LazyMarketCompanion.Inventory;

/// <summary>
/// The "Inventory" tab of the LMC window. Four sections: who handles a stack (the hover box's switch and
/// AutoRetainer coupling status), space at a glance (read-only), the venture-loot sorter (preview; the VENDOR
/// bucket is the only live button, GC delivery and desynth are hand-off previews), and the bags -> Armoury
/// gear mover (button, undo, optional idle mode, default off). Drawing only - every decision is in
/// Inventory/Core and every action in <see cref="InventoryService"/>.
/// </summary>
internal sealed class InventoryTab
{

  private readonly InventoryService _s;
  private readonly TelemetryGuard _guard = LalaTelemetry.CreateGuard("inventory.tab", "Inventory tab");
  private string _retainer = string.Empty;

  public InventoryTab(InventoryService service) => _s = service;

  public void Draw()
  {
    if (!_guard.TryEnter())
    {
      MarketChrome.Notice("失败 · 库存页连续出错后已停止，稍后会自动重试（详情见插件日志）。", UiState.Failed);
      return;
    }
    try
    {
      DrawInner();
    }
    catch (Exception ex)
    {
      _guard.Failed(ex);
    }
  }

  private void DrawInner()
  {
    if (_s.BatchRunning)
    {
      MarketChrome.Notice("运行中 · " + _s.BatchStatus, UiState.Running);
      ImGui.Dummy(new Vector2(0, 4));
      if (MarketChrome.StopButton("停止##invstop"))
        _s.Cancel();
      ImGui.Dummy(new Vector2(0, 8));
    }

    MarketChrome.Card("inventory_owners", () =>
    {
      MarketChrome.CardHeader("谁在处理这组物品", "查看归属，以及 AutoRetainer 现有的只读状态。");
      DrawOwners();
    });
    MarketChrome.Card("inventory_space", () =>
    {
      MarketChrome.CardHeader("空间概览", "当前与最近一次记录的容量，以及可配置的低空间预警。");
      DrawSpace();
    });
    MarketChrome.Card("inventory_venture", () =>
    {
      MarketChrome.CardHeader("探险战利品", "预览现有的分类；只有已稳定的向 NPC 出售操作可以执行。");
      DrawVentureLoot();
    });
    MarketChrome.Card("inventory_gear", () =>
    {
      MarketChrome.CardHeader("装备移入兵装库", "手动批量转移、撤销，以及默认关闭的空闲自动模式。");
      DrawGearMover();
    });
    MarketChrome.Card("inventory_log", () =>
    {
      MarketChrome.CardHeader("操作日志", "来自现有追加式审计记录的近期库存操作。", $"{_s.RecentLines.Count} 行");
      DrawLog();
    });
  }

  /// <summary>Places the next button on the current line when it fits, otherwise on the next one.</summary>
  private static void FlowNext(ref bool first, float rightEdge, float width)
  {
    if (!first && ImGui.GetItemRectMax().X + 8 + width <= rightEdge)
      ImGui.SameLine(0, 8);
    first = false;
  }

  private static string Plural(int n, string one, string many) => n == 1 ? one : many;

  // =====================================================================================

  private void DrawOwners()
  {
    var c = Plugin.Configuration;
    var tip = c.InventoryOwnerTooltip;
    if (MarketChrome.Toggle("在游戏物品提示下方显示“谁在处理这组物品”", ref tip)) { c.InventoryOwnerTooltip = tip; c.Save(); }
    Tip("把鼠标悬停在背包、雇员背包或兵装库中的一组物品上时，会在提示下方增加一个区域，列出所有会\r\n" +
        "移动、出售、丢弃或保护该物品的插件：LMC 自动上架与分类分配、AutoRetainer 寄存计划、\r\n" +
        "向 NPC 出售 / 丢弃 / 精制 / 保护清单，以及套装。没有任何插件处理时会显示“没有插件处理这组物品”。");

    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 8));
    var ar = _s.Ar;
    if (ar.Available)
    {
      var im = ar.Im;
      MarketChrome.Secondary($"AutoRetainer（读取其配置文件）：{ar.Plans.Count} 个寄存计划，已分配 {ar.PlanByRetainer.Count} 个；" +
        $"出售给 NPC 清单 {im.VendorHard.Count} 条（另有 {im.VendorSoft.Count} 条软规则，自动出售 {(im.AutoVendorEnabled ? "开启" : "关闭")}），" +
        $"丢弃 {im.Discard.Count}，精制 {im.Desynth.Count}，保护 {im.Protect.Count}；探险日志 {(ar.RecordStats ? "开启" : "关闭")}。");
    }
    else
    {
      var status = ar.Status.TrimEnd('.');
      var subject = status.StartsWith("AutoRetainer", StringComparison.Ordinal) ? status : $"AutoRetainer: {status}";
      MarketChrome.Notice($"受阻 · {subject}。在这期间不会显示它的清单，也不会整理探险战利品。", UiState.Blocked);
    }
    ImGui.Dummy(new Vector2(0, 8));
    if (ImGui.Button("重新读取##arreread"))
      _s.RequestArRefresh();
  }

  // =====================================================================================

  private void DrawSpace()
  {
    var c = Plugin.Configuration;
    var low = c.InventoryLowSpaceSlots;
    if (MarketChrome.Field("空闲背包 / 雇员格数低于此值时警告", width => MarketChrome.IntInput("##invlow", ref low, width)))
    { c.InventoryLowSpaceSlots = Math.Clamp(low, 0, 175); c.Save(); }
    var lowA = c.InventoryArmouryLowSlots;
    if (MarketChrome.Field("兵装库每页空闲格数低于此值时警告", width => MarketChrome.IntInput("##invlowa", ref lowA, width)))
    { c.InventoryArmouryLowSlots = Math.Clamp(lowA, 0, 50); c.Save(); }
    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 8));

    var retainers = _s.RetainerNames();
    var withIntake = retainers.Count > 0;
    var columns = withIntake ? 5 : 4;
    var avail = MarketChrome.Avail();
    var flags = avail < 760 ? ImGuiTableFlags.ScrollX : ImGuiTableFlags.None;
    if (!MarketChrome.BeginTable("##invspace", columns, flags, new Vector2(avail, 0)))
      return;
    ImGui.TableSetupColumn("位置", ImGuiTableColumnFlags.WidthStretch, 2.2f);
    ImGui.TableSetupColumn("空闲", ImGuiTableColumnFlags.WidthFixed, 64);
    ImGui.TableSetupColumn("已用 / 容量", ImGuiTableColumnFlags.WidthFixed, 110);
    ImGui.TableSetupColumn("最近记录", ImGuiTableColumnFlags.WidthFixed, 190);
    if (withIntake)
      ImGui.TableSetupColumn("探险入库", ImGuiTableColumnFlags.WidthStretch, 2.5f);
    if (withIntake)
      MarketChrome.TableHeader(("位置", false), ("空闲", true), ("已用 / 容量", true), ("最近记录", false), ("探险入库", false));
    else
      MarketChrome.TableHeader(("位置", false), ("空闲", true), ("已用 / 容量", true), ("最近记录", false));

    var now = InventoryService.NowMs;
    var bagSize = 0;
    var bagUsed = 0;
    foreach (var t in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
    {
      var (s, u) = _s.Container(t);
      bagSize += s;
      bagUsed += u;
    }
    Row("背包", bagSize, bagUsed, "实时", c.InventoryLowSpaceSlots, null, withIntake);
    foreach (var (slot, type) in InventoryService.ArmouryPages)
    {
      var (s, u) = _s.Container(type);
      Row("兵装库：" + ArmourySlots.Label(slot), s, u, "实时", c.InventoryArmouryLowSlots, null, withIntake);
    }

    var ch = _s.Character;
    RowSeen("鞍囊", ch?.Saddlebag, now, c.InventoryLowSpaceSlots, withIntake);
    if (ch?.PremiumSaddlebag != null)
      RowSeen("高级鞍囊", ch.PremiumSaddlebag, now, c.InventoryLowSpaceSlots, withIntake);

    foreach (var name in retainers)
    {
      var seen = ch != null && ch.Retainers.TryGetValue(name, out var r) ? r : null;
      var best = seen == null ? null : InventoryState.BestSpace(seen);
      var intake = ArVentureStats.Summarize(_s.VentureRecords(name), now / 1000);
      var intakeText = intake.PerDay7d <= 0 && intake.Last24h == 0
        ? "-"
        : $"{intake.PerDay7d:0.#}/天（7 天），24 小时内 {intake.Last24h} 个";
      if (best is { } b)
      {
        var free = SpaceMath.Free(b.Capacity, b.Used);
        var days = SpaceMath.DaysUntilFull(free, intake.PerDay7d);
        if (days is { } d)
          intakeText += $"——约 {d:0.#} 天后占满";
        Row("雇员 " + name, b.Capacity, b.Used, SpaceMath.Age(b.SeenUnixMs, now) + (b.Source == "bell" ? "（传唤铃）" : string.Empty), c.InventoryLowSpaceSlots, intakeText, withIntake);
      }
      else
      {
        ImGui.TableNextRow();
        ImGui.TableNextColumn(); MarketChrome.CellText("雇员 " + name);
        ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
        ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
        ImGui.TableNextColumn(); MarketChrome.CellText("尚无记录（请访问传唤铃）", Theme.TextSecondary);
        if (withIntake) { ImGui.TableNextColumn(); MarketChrome.CellText(intakeText); }
      }
    }
    ImGui.EndTable();
  }

  private const string Dash = "–";

  private static void Row(string label, int size, int used, string seen, int threshold, string? intake, bool withIntake)
  {
    ImGui.TableNextRow();
    ImGui.TableNextColumn();
    MarketChrome.CellText(label);
    if (size <= 0)
    {
      ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
      ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
      ImGui.TableNextColumn(); MarketChrome.CellText("未载入", Theme.TextSecondary);
      if (withIntake) { ImGui.TableNextColumn(); MarketChrome.CellText(intake ?? string.Empty); }
      return;
    }
    var free = SpaceMath.Free(size, used);
    ImGui.TableNextColumn();
    MarketChrome.CellRight(free.ToString(), SpaceMath.Low(free, threshold) ? Theme.StateAmber : null);
    ImGui.TableNextColumn(); MarketChrome.CellRight($"{used} / {size}");
    ImGui.TableNextColumn(); MarketChrome.CellText(seen, Theme.TextSecondary);
    if (withIntake) { ImGui.TableNextColumn(); MarketChrome.CellText(intake ?? string.Empty); }
  }

  private static void RowSeen(string label, ContainerSeen? seen, long now, int threshold, bool withIntake)
  {
    if (seen == null)
    {
      ImGui.TableNextRow();
      ImGui.TableNextColumn(); MarketChrome.CellText(label);
      ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
      ImGui.TableNextColumn(); MarketChrome.CellRight(Dash, Theme.TextSecondary);
      ImGui.TableNextColumn(); MarketChrome.CellText("打开一次即可记录", Theme.TextSecondary);
      if (withIntake) ImGui.TableNextColumn();
      return;
    }
    Row(label, seen.Size, seen.Used, SpaceMath.Age(seen.SeenUnixMs, now), threshold, null, withIntake);
  }

  // =====================================================================================

  private void DrawVentureLoot()
  {
    var c = Plugin.Configuration;
    MarketChrome.Secondary("探险战利品 = 雇员自己背包中的一组物品，且 AutoRetainer 对该雇员的探险日志在回溯时间内将其记录为“快速探索”奖励，" +
      "并且雇员背包中该物品的数量不超过这些奖励送来的总数。" +
      "可上架库存（灰色标记）绝不会被出售给 NPC 或整理——始终为“保留”。自动上架库存、AutoRetainer 寄存计划物品、" +
      "套装物品以及任何不确定的物品也都始终为“保留”。只有不可上架的拾取物才会分类（军票交付 / 精制仅为预览）。");
    ImGui.Dummy(new Vector2(0, 8));

    var days = c.VentureLootLookbackDays;
    if (MarketChrome.Field("回溯天数", width => MarketChrome.IntInput("##vllook", ref days, width), "天")) { c.VentureLootLookbackDays = Math.Clamp(days, 1, 365); c.Save(); }
    var hq = c.VentureLootAllowHq;
    if (MarketChrome.Toggle("整理 HQ 探险战利品##vlhq", ref hq)) { c.VentureLootAllowHq = hq; c.Save(); }
    Tip("关闭（默认）：HQ 探险战利品一律保留。");
    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 8));

    var names = _s.RetainerNames();
    if (names.Count == 0)
    {
      MarketChrome.Notice("空 · 尚未记录任何雇员。请访问传唤铃以建立库存历史。", UiState.Empty);
      return;
    }
    if (!names.Contains(_retainer))
      _retainer = names.FirstOrDefault(n => n == _s.SettledRetainer()) ?? names[0];

    // Summary across retainers. (No price check: marketable stock is never vendored, so nothing here needs a price.)
    var plans = names.ToDictionary(n => n, n => _s.VenturePreview(n, out _));
    if (MarketChrome.BeginTable("##vlsum", 6, ImGuiTableFlags.None, new Vector2(MarketChrome.Avail(), 0)))
    {
      ImGui.TableSetupColumn("雇员", ImGuiTableColumnFlags.WidthStretch, 2);
      ImGui.TableSetupColumn("出售给 NPC", ImGuiTableColumnFlags.WidthFixed, 92);
      ImGui.TableSetupColumn("军票", ImGuiTableColumnFlags.WidthFixed, 56);
      ImGui.TableSetupColumn("精制", ImGuiTableColumnFlags.WidthFixed, 64);
      ImGui.TableSetupColumn("保留", ImGuiTableColumnFlags.WidthFixed, 64);
      ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 72);
      MarketChrome.TableHeader(("雇员", false), ("出售给 NPC", true), ("军票", true), ("精制", true), ("保留", true), ("", false));
      foreach (var n in names)
      {
        var p = plans[n];
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, 0.5f));
        if (ImGui.Selectable(n + "##vlsel" + n, n == _retainer, ImGuiSelectableFlags.SpanAllColumns, new Vector2(0, 24)))
          _retainer = n;
        ImGui.PopStyleVar();
        ImGui.TableNextColumn(); MarketChrome.CellRight(p.Count(LootBucket.Vendor).ToString());
        ImGui.TableNextColumn(); MarketChrome.CellRight(p.Count(LootBucket.GcDelivery).ToString());
        ImGui.TableNextColumn(); MarketChrome.CellRight(p.Count(LootBucket.Desynth).ToString());
        ImGui.TableNextColumn(); MarketChrome.CellRight(p.Count(LootBucket.Keep).ToString());
        ImGui.TableNextColumn(); MarketChrome.CellText(n == _s.SettledRetainer() ? "已打开" : string.Empty, Theme.TextSecondary);
      }
      ImGui.EndTable();
    }

    DrawRetainerLoot(_retainer);
  }

  private void DrawRetainerLoot(string retainer)
  {
    var plan = _s.VenturePreview(retainer, out var live);
    var seen = _s.Character is { } ch && ch.Retainers.TryGetValue(retainer, out var r) ? r.PagesSeenUnixMs : 0;
    ImGui.Dummy(new Vector2(0, 12));
    ImGui.TextUnformatted($"雇员 {retainer}：");
    ImGui.SameLine(0, 0);
    MarketChrome.StateText(live ? "实时（其背包已打开）" : $"最近记录：{SpaceMath.Age(seen, InventoryService.NowMs)}——打开其背包后才能操作", live ? UiState.Ready : UiState.Idle);
    foreach (var note in plan.Notes)
      MarketChrome.Notice(note, UiState.Blocked);
    ImGui.Dummy(new Vector2(0, 4));

    // ONE button per bucket. VENDOR is the only live one; GC delivery and desynth hand off to the plugins
    // that already do them from the bags; KEEP is the absence of an action.
    var ops = VentureLoot.VendorOps(plan);
    var est = ops.Sum(o => o.EstGil);
    var blocker = ops.Count == 0 ? "“出售给 NPC”分类中没有物品" : _s.VendorBlocker(retainer);
    var right = ImGui.GetCursorScreenPos().X + MarketChrome.Avail();
    var first = true;
    var vendorLabel = $"向 NPC 出售 {ops.Count} 组（约 {est:N0} 金币）";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(vendorLabel));
    if (blocker != null) ImGui.BeginDisabled();
    if (ImGui.Button(vendorLabel + "##vlvendor"))
      _s.StartVendor(retainer, ops);
    if (blocker != null) ImGui.EndDisabled();
    TipAlways(blocker == null
      ? "通过该雇员出售这些堆叠（“让雇员出售物品”，与自动上架的价值门槛使用同一调用）。\r\n" +
        "每次出售前都会重新读取该堆叠；第一次失败就会停止本轮操作。每笔出售都会写入操作日志。\r\n" +
        "已售出的堆叠可在雇员离开前从雇员处买回。"
      : "现在无法执行：" + blocker + "。\r\n可上架库存（灰色标记）绝不会出售给 NPC，不可上架库存也无法估价，因此该分类会保持为空。");

    var gcLabel = $"军票交付：{plan.Count(LootBucket.GcDelivery)}（交接）";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(gcLabel));
    ImGui.BeginDisabled();
    ImGui.Button(gcLabel + "##vlgc");
    ImGui.EndDisabled();
    TipAlways("仅预览。绿色装备可交给大国防联军专家交付：把它移到背包，然后交给 AutoDuty 或\r\n" +
              "AutoRetainer 的军票交付功能处理。LMC 不会代为交付（这需要未经验证的新机制）。");

    var desynthLabel = $"精制：{plan.Count(LootBucket.Desynth)}（交接）";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(desynthLabel));
    ImGui.BeginDisabled();
    ImGui.Button(desynthLabel + "##vldesynth");
    ImGui.EndDisabled();
    TipAlways("仅预览。PandorasBox（全部精制）或 AutoRetainer 的精制功能会从背包处理这些物品。\r\n" +
              "LMC 不会代为精制（这需要未经验证的新机制）。");

    var keepLabel = $"保留：{plan.Count(LootBucket.Keep)}";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(keepLabel));
    MarketChrome.Tag(keepLabel);
    ImGui.Dummy(new Vector2(0, 8));

    if (plan.Rows.Count == 0)
    {
      MarketChrome.Notice("空 · 所选回溯时间内，该雇员没有探险战利品。", UiState.Empty);
      return;
    }

    var rowsHeight = MarketChrome.FrozenTableHeight(plan.Rows.Count, 56f);
    if (!MarketChrome.BeginTable("##vlrows", 5, rowsHeight > 0 ? ImGuiTableFlags.ScrollY : ImGuiTableFlags.None, new Vector2(MarketChrome.Avail(), rowsHeight)))
      return;
    if (rowsHeight > 0)
      ImGui.TableSetupScrollFreeze(0, 1);
    ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch, 2);
    ImGui.TableSetupColumn("数量", ImGuiTableColumnFlags.WidthFixed, 56);
    ImGui.TableSetupColumn("分类", ImGuiTableColumnFlags.WidthFixed, 112);
    ImGui.TableSetupColumn("原因", ImGuiTableColumnFlags.WidthStretch, 4);
    ImGui.TableSetupColumn("放行", ImGuiTableColumnFlags.WidthFixed, 64);
    MarketChrome.TableHeader(("物品", false), ("数量", true), ("分类", false), ("原因", false), ("放行", false));
    var optIns = Plugin.Configuration.VentureLootOptIns;
    foreach (var row in plan.Rows.OrderBy(x => x.Bucket).ThenBy(x => x.Stack.Container).ThenBy(x => x.Stack.Slot))
    {
      ImGui.PushID($"{row.Stack.Container}:{row.Stack.Slot}");
      ImGui.TableNextRow();
      ImGui.TableNextColumn();
      ImGui.AlignTextToFramePadding();
      MarketChrome.CellText(ItemNameResolver.GetItemName(row.Stack.ItemId) + (row.Stack.Hq ? MarketChrome.HqMark : string.Empty), null, row.Stack.Hq ? MarketChrome.HqMark : "");
      Tip($"物品 {row.Stack.ItemId}，{InventoryActionLine.Slot(row.Stack.Container, row.Stack.Slot)}，快速探索在回溯时间内送入 {row.Delivered} 个");
      ImGui.TableNextColumn();
      ImGui.AlignTextToFramePadding();
      MarketChrome.CellRight(row.Stack.Quantity.ToString());
      ImGui.TableNextColumn();
      var (label, state) = row.Bucket switch
      {
        LootBucket.Vendor => ("出售给 NPC", UiState.Ready),
        LootBucket.GcDelivery => ("军票", UiState.Blocked),
        LootBucket.Desynth => ("精制", UiState.Blocked),
        _ => (row.IsLoot ? "保留" : "非战利品", UiState.Idle),
      };
      ImGui.AlignTextToFramePadding();
      MarketChrome.StateText(label, state);
      ImGui.TableNextColumn();
      ImGui.AlignTextToFramePadding();
      ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
      ImGui.TextUnformatted(row.Reason + (row.Bucket == LootBucket.Vendor ? $" (~{row.EstGil:N0} gil)" : string.Empty));
      ImGui.PopTextWrapPos();
      ImGui.TableNextColumn();
      var opted = optIns.Contains(row.Stack.ItemId);
      if (row.OptInRail != null || opted)
      {
        var v = opted;
        if (MarketChrome.Toggle("##optin", ref v))
          _s.SetOptIn(row.Stack.ItemId, v, row.OptInRail ?? "opted");
        Tip("允许该物品绕过“唯一 / 不可交易 / 稀有”限制。其他所有限制仍然生效。");
      }
      ImGui.PopID();
    }
    ImGui.EndTable();
  }

  // =====================================================================================

  private void DrawGearMover()
  {
    var c = Plugin.Configuration;
    MarketChrome.Secondary("把可装备的物品从背包移到对应的兵装库页面。绝不会移动 LMC 或 AutoRetainer 正在处理的堆叠" +
      "（自动上架清单、分类分配、寄存计划、出售给 NPC / 丢弃 / 精制清单），也不会移动套装物品或移入已满的页面。" +
      "每次移动都会记入日志，且上一批可以撤销。");
    ImGui.Dummy(new Vector2(0, 8));

    var idle = c.GearMoverWhenIdle;
    if (MarketChrome.Toggle("全部空闲时自动移动装备##gmidle", ref idle)) { c.GearMoverWhenIdle = idle; c.Save(); }
    Tip("默认关闭。空闲 = 不在战斗、副本、制作、采集、过场动画或游戏内窗口/事件中，并且\r\n" +
        "AutoRetainer、AutoDuty、Artisan、GatherBuddy Reborn 以及 LMC 自身的自动化全部空闲，持续 20 秒。\r\n" +
        $"每轮最多移动 {InventoryService.IdleMoveCap} 件，每分钟一轮。");
    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 8));
    var verdict = _s.LastIdle;
    MarketChrome.Notice(verdict.Idle ? "就绪 · 已满足空闲条件" : "空闲 · " + string.Join("；", verdict.Why), verdict.Idle ? UiState.Ready : UiState.Idle);
    if (_s.IdleBackoffMinutesLeft > 0)
    {
      ImGui.Dummy(new Vector2(0, 8));
      MarketChrome.Notice($"受阻 · 上一次空闲轮次中有移动失败；空闲模式会再等待 {_s.IdleBackoffMinutesLeft} 分钟（原因见操作日志）。", UiState.Blocked);
    }
    ImGui.Dummy(new Vector2(0, 8));

    var preview = _s.GearPreview(0);
    var blocker = preview.Ops.Count == 0 ? "没有可移动的装备" : _s.MoveBlocker();
    var n = Math.Min(preview.Ops.Count, InventoryService.ManualMoveCap);
    var right = ImGui.GetCursorScreenPos().X + MarketChrome.Avail();
    var first = true;
    var moveLabel = $"将 {n} 件装备移入兵装库";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(moveLabel));
    if (blocker != null) ImGui.BeginDisabled();
    if (ImGui.Button(moveLabel + "##gmmove"))
      _s.StartGearMoves("manual");
    if (blocker != null) ImGui.EndDisabled();
    TipAlways(blocker == null ? $"最多移动 {InventoryService.ManualMoveCap} 件，每件移动前都会重新检查。" : "现在无法执行：" + blocker);

    var last = _s.LastGearBatch;
    var undoBlocker = last.Count == 0 ? "没有可撤销的移动" : _s.MoveBlocker();
    var undoLabel = $"撤销上一批（{last.Count}）";
    FlowNext(ref first, right, MarketChrome.ButtonWidth(undoLabel));
    if (undoBlocker != null) ImGui.BeginDisabled();
    if (ImGui.Button(undoLabel + "##gmundo"))
      _s.StartUndo();
    if (undoBlocker != null) ImGui.EndDisabled();
    TipAlways(undoBlocker == null ? "把上一批装备移回背包（只处理仍留在被移入位置的装备）。" : "现在无法执行：" + undoBlocker);
    ImGui.Dummy(new Vector2(0, 4));

    if (preview.Ops.Count > 0 && ImGui.TreeNode($"将移动（{preview.Ops.Count}）##gmops"))
    {
      foreach (var op in preview.Ops)
        ImGui.TextUnformatted($"{ItemNameResolver.GetItemName(op.ItemId)}{(op.Hq ? "（HQ）" : string.Empty)}：{InventoryActionLine.Slot(op.SrcContainer, op.SrcSlot)} → 兵装库 {ArmourySlots.Label(op.Target)}");
      ImGui.TreePop();
    }
    if (preview.Skipped.Count > 0 && ImGui.TreeNode($"留在背包（{preview.Skipped.Count}）##gmskip"))
    {
      foreach (var sk in preview.Skipped)
        MarketChrome.Secondary($"{ItemNameResolver.GetItemName(sk.Stack.ItemId)}{(sk.Stack.Hq ? "（HQ）" : string.Empty)}：{sk.Reason}");
      ImGui.TreePop();
    }
  }

  // =====================================================================================

  private void DrawLog()
  {
    MarketChrome.Secondary("追加式审计文件：" + _s.ActionsPath);
    MarketChrome.Secondary("每个库存操作都会在该文件与插件日志中各写入一行 IV| 记录。");
    var lines = _s.RecentLines;
    if (lines.Count == 0)
    {
      ImGui.Dummy(new Vector2(0, 4));
      MarketChrome.Notice("空 · 本次会话还没有库存操作。", UiState.Empty);
      return;
    }
    ImGui.Dummy(new Vector2(0, 4));
    ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ShellBar);
    ImGui.PushStyleColor(ImGuiCol.Border, Theme.SurfaceBorder);
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
    var open = ImGui.BeginChild("##invlog", new Vector2(MarketChrome.Avail(), 160), true);
    ImGui.PopStyleVar();
    ImGui.PopStyleColor(2);
    if (open)
    {
      for (var i = lines.Count - 1; i >= 0; i--)
        ImGui.TextWrapped(lines[i]);
    }
    ImGui.EndChild();
  }

  private static void Tip(string text)
  {
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip(text);
  }

  /// <summary>Tooltip that also shows on a disabled item (why a button is greyed out matters most).</summary>
  private static void TipAlways(string text)
  {
    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
      ImGui.SetTooltip(text);
  }
}
