using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using static ECommons.GenericHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using LalaUiKit;
using LazyMarketCompanion.AutoMarket;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace LazyMarketCompanion.Windows;

public sealed class ConfigWindow : Window
{
  private static readonly string[] _virtualKeyStrings = Enum.GetNames<VirtualKey>();
  private enum Tab { None, AutoMarket, PriceLimits }
  private enum PageId { AutoMarket, Inventory, PriceMatching, PriceLimits, Setup }
  private sealed record MarketPage(PageId Id, string Group, string Title, string Description);

  private static readonly MarketPage[] Pages =
  [
    new(PageId.AutoMarket, "市场", "自动上架", "常售物品、库存来源、上架限制与分类分配。"),
    new(PageId.PriceMatching, "市场", "价格匹配", "布告板匹配、回退价格、计时、消息与诊断。"),
    new(PageId.PriceLimits, "市场", "价格上下限", "按物品设置匹配价格适用的最低与最高单价。"),
    new(PageId.Inventory, "库存", "库存", "背包空间概览、探险战利品、物品归属与装备转移。"),
    new(PageId.Setup, "设置", "雇员与快捷键", "雇员选择、快捷键、悬停按钮与问题报告。"),
  ];

  private Tab _forceTab = Tab.None;
  private PageId _currentPage = PageId.AutoMarket;
  private MarketPage CurrentPage => Pages.First(page => page.Id == _currentPage);

  // Auto-market item search
  private string _search = string.Empty;
  private List<(uint Id, string Name, bool CanHq)> _searchResults = [];
  private string _lastSearch = string.Empty;
  private bool _searchHq;

  // Protected items search (window state only; protection itself is saved in Configuration).
  private string _protectSearch = string.Empty;
  private string _protectLastSearch = string.Empty;
  private List<(uint Id, string Name, bool CanHq)> _protectSearchResults = [];

  // Auto-Market entries list: search box + quick filters (0.2.8.29). Window state only - never saved, and
  // OnClose resets it, so the list opens unfiltered. The view caches the filtered rows (see
  // AutoMarketEntriesFilter.View): names are resolved and rows sorted when a filter or the list changes,
  // not every frame.
  private string _entriesText = string.Empty;
  private int _entriesState;
  private int _entriesQuality;
  private uint _entriesCategory;
  private readonly AutoMarketEntriesFilter.View _entriesView = new();
  private AutoMarketEntriesFilter.Criteria _entriesLogged = AutoMarketEntriesFilter.Criteria.Default;
  private string[] _entriesCategoryNames = ["所有分类"];
  private int _entriesCategoryNamesAt = -1;
  private static readonly string[] EntriesStateItems = ["全部状态", "仅启用", "仅停用"];
  private static readonly string[] EntriesQualityItems = ["全部品质", "仅 HQ", "仅 NQ"];

  // Narrow layout: wrapped line count of each entry's name card, so a card scrolled out of view costs a
  // cached lookup, not a text wrap and a dozen widgets. Cleared when the wrap width changes.
  private readonly Dictionary<string, int> _cardNameLines = [];
  private float _cardNameWidth;

  /// <summary>
  /// 0.1.53.0: read-only feed for the quarantined-moves list below (wired in Plugin.cs to the
  /// live reconciliation ledger). A Func, not a reference, so the window never owns automation
  /// state - it renders whatever the ledger holds at draw time.
  /// </summary>
  internal Func<IReadOnlyList<(string Key, DateTime RecordedAtUtc)>>? ReconcileLedgerSource { get; set; }

  /// <summary>
  /// 0.1.58.0: the quarantined-moves list is no longer read-only. A hold left over from a
  /// transient condition would otherwise sit out its whole 24-hour retry window while the stack
  /// stays put, which reads in the inventory as an item that simply will not move. These release
  /// one entry, or all of them; the stack itself is not touched, it just becomes plannable again
  /// on the next sweep. Funcs, not references, so the window never owns automation state.
  /// </summary>
  internal Func<string, bool>? ReconcileLedgerRelease { get; set; }

  /// <summary>0.1.58.0: see <see cref="ReconcileLedgerRelease"/>.</summary>
  internal Func<int>? ReconcileLedgerReleaseAll { get; set; }

  /// <summary>The Inventory tab's draw (Inventory/InventoryTab.cs), wired in Plugin.cs. Null = no tab.</summary>
  internal System.Action? DrawInventoryTab { get; set; }

  /// <summary>
  /// The bag reader behind the "Inventory panel" card's counts and bulk plans (wired in Plugin.cs): the same
  /// <see cref="AutoMarketBagView"/> read the docked panel lists from. Null = no counts and no bulk actions.
  /// </summary>
  internal Inventory.InventoryService? BagSource { get; set; }

  // The "Inventory panel" card's bulk plan for this frame (null when the card was not drawn) and the
  // confirmation to open: opened at window scope after the body so the modal shares its id stack.
  private AutoMarketPanelModel.BulkPlan? _panelBulk;
  private int _pendingPanelPopup;

  /// <summary>Live automation state for the shell pill and footer (wired in Plugin.cs). Null reads idle.</summary>
  internal Func<bool>? AutomationBusy { get; set; }

  /// <summary>The footer Stop's cancel - the same cancel the retainer overlay's Cancel button uses (wired in Plugin.cs).</summary>
  internal Action<string>? CancelAutomation { get; set; }

  public ConfigWindow()
    : base("Lazy Market Companion")
  {
    Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 420), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
  }

  public void OpenAutoMarketTab() { IsOpen = true; _forceTab = Tab.AutoMarket; }
  public void OpenPriceLimitsTab() { IsOpen = true; _forceTab = Tab.PriceLimits; }

  /// <summary>The shell draws its own full-bleed bands from the window edge, so the window itself carries no padding.</summary>
  public override void PreDraw()
  {
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
  }

  public override void PostDraw()
  {
    ImGui.PopStyleVar();
  }

  /// <summary>The entries list's search box and quick filters are a search box's state: gone when the window closes.</summary>
  public override void OnClose()
  {
    _entriesText = string.Empty;
    _entriesState = 0;
    _entriesQuality = 0;
    _entriesCategory = 0;
  }

  public override void Draw()
  {
    MarketChrome.PushFrame();
    try
    {
      DrawFrame();
    }
    finally
    {
      MarketChrome.PopFrame();
    }
  }

  private UiState CurrentState()
  {
    var busy = AutomationBusy?.Invoke() ?? false;
    return busy ? UiState.Running : !Plugin.Configuration.AutoMarketEnabled ? UiState.Idle : Plugin.Configuration.AutoMarketItems.Count == 0 ? UiState.Empty : UiState.Ready;
  }

  private void DrawFrame()
  {
    if (_forceTab == Tab.AutoMarket)
      _currentPage = PageId.AutoMarket;
    else if (_forceTab == Tab.PriceLimits)
      _currentPage = PageId.PriceLimits;

    var groups = Pages.Select(page => page.Group).Distinct().ToArray();
    var nav = groups.Select(group => new MarketChrome.NavTab(group, CurrentPage.Group == group)).ToArray();
    MarketChrome.HeaderBand("Lazy Market Companion", CurrentState(), nav, out var navClicked, out var brandClicked, out var closeClicked);
    if (navClicked >= 0)
      _currentPage = Pages.First(page => page.Group == groups[navClicked]).Id;
    if (brandClicked)
      _currentPage = PageId.AutoMarket;
    if (closeClicked)
      IsOpen = false;

    // Sub-navigation only exists for a group with two or more pages.
    var features = Pages.Where(page => page.Group == CurrentPage.Group).ToArray();
    if (features.Length >= 2)
    {
      MarketChrome.SubNavBand(features.Select(page => page.Title).ToArray(), Array.FindIndex(features, page => page.Id == _currentPage), out var featureClicked);
      if (featureClicked >= 0)
        _currentPage = features[featureClicked].Id;
    }
    MarketChrome.PageHeader(CurrentPage.Title, CurrentPage.Description, LiveCount());

    var busy = AutomationBusy?.Invoke() ?? false;
    var footerHeight = MarketChrome.FooterHeight(ImGui.GetWindowWidth(), busy);
    _panelBulk = null;
    if (MarketChrome.BeginBody(footerHeight))
    {
      switch (_currentPage)
      {
        case PageId.AutoMarket: DrawAutoMarket(); break;
        case PageId.Inventory:
          if (DrawInventoryTab is not null)
            DrawInventoryTab();
          else
            MarketChrome.Notice("需要设置 · 库存服务不可用。", UiState.NeedsSetup);
          break;
        case PageId.PriceMatching: DrawGeneralConfig(); break;
        case PageId.PriceLimits: DrawItemPriceLimits(); break;
        case PageId.Setup: DrawRetainersAndHotkeys(); break;
      }
    }
    MarketChrome.EndBody();
    DrawPanelModals();
    DrawFooter();
    _forceTab = Tab.None;
  }

  private string LiveCount()
  {
    var c = Plugin.Configuration;
    return _currentPage switch
    {
      PageId.AutoMarket => $"已启用 {c.AutoMarketItems.Count(entry => entry.Enabled)} 项 · 共 {c.AutoMarketItems.Count} 项",
      PageId.PriceMatching => $"已缓存 {c.SeenRetainers.Count} 名雇员 · {UndercutModeText(c.UndercutMode)}",
      PageId.PriceLimits => $"{c.ItemPriceLimits.Count} 条价格限制",
      PageId.Inventory => $"{c.CategoryRetainerRules.Count} 条分配规则 · {c.VentureLootOptIns.Count} 项战利品放行",
      PageId.Setup when c.EnabledRetainerNames.Contains(Configuration.ALL_DISABLED_SENTINEL) => "已跳过全部雇员",
      PageId.Setup when c.EnabledRetainerNames.Count == 0 => "全部雇员已启用",
      PageId.Setup => $"已启用 {c.EnabledRetainerNames.Count} 名雇员",
      _ => string.Empty,
    };
  }

  private void DrawFooter()
  {
    var busy = AutomationBusy?.Invoke() ?? false;
    var state = CurrentState();
    var action = busy ? "正在执行市场操作" : !Plugin.Configuration.AutoMarketEnabled ? "自动上架已关闭" : Plugin.Configuration.AutoMarketItems.Count == 0 ? "没有自动上架条目" : "正在监控自动上架清单";
    var detail = busy ? "“停止”会取消当前操作。" : Plugin.Configuration.AutoMarketEnabled && Plugin.Configuration.AutoMarketItems.Count == 0 ? "请在“自动上架”页面或库存右键菜单中添加物品。" : $"已配置 {Plugin.Configuration.AutoMarketItems.Count} 个条目 · {Plugin.Configuration.ItemPriceLimits.Count} 条价格限制";
    MarketChrome.Footer(state, action, detail, busy ? "停止" : null, busy ? () => CancelAutomation?.Invoke("从配置窗口取消") : null);
  }

  private static string UndercutModeText(UndercutMode mode) => mode == UndercutMode.Percentage ? "百分比" : "固定金额";

  // =====================================================================================
  // Auto-Market tab
  // =====================================================================================

  private static bool ComboField(string label, string id, ref int index, string[] items)
  {
    var local = index;
    var changed = MarketChrome.Field(label, width => MarketChrome.Combo(id, ref local, items, width));
    if (changed)
      index = local;
    return changed;
  }

  private static bool IntField(string label, string id, ref int value, string? unit = null)
  {
    var local = value;
    var changed = MarketChrome.Field(label, width => MarketChrome.IntInput(id, ref local, width), unit);
    if (changed)
      value = local;
    return changed;
  }

  private void DrawAutoMarket()
  {
    var c = Plugin.Configuration;
    var total = c.AutoMarketItems.Count;
    var enabledCount = c.AutoMarketItems.Count(entry => entry.Enabled);

    MarketChrome.StatCards(
      new MarketChrome.Stat("自动上架清单", total.ToString(), "已配置的物品与品质条目"),
      new MarketChrome.Stat("已启用条目", enabledCount.ToString(), "可参与下一轮上架", total > 0 ? $"/ {total}" : null, total > 0 ? (float)enabledCount / total : null),
      new MarketChrome.Stat("分类分配", c.CategoryRetainerRules.Count.ToString(), "明确指定给雇员的分类"));

    MarketChrome.Card("automation", () =>
    {
      MarketChrome.CardHeader("自动化", "现有开关与限制仍写入同一份已保存的设置。");
      var enabled = c.AutoMarketEnabled;
      if (MarketChrome.Toggle("启用自动上架", ref enabled)) { c.AutoMarketEnabled = enabled; c.Save(); }
      Tip("总开关。关闭后，“自动上架”按钮与 AutoRetainer 联动都不会执行任何操作。");

      var markers = c.AutoMarketMarkersEnabled;
      if (MarketChrome.Toggle("在背包中显示自动上架标记", ref markers)) { c.AutoMarketMarkersEnabled = markers; c.Save(); }
      Tip("在自动上架清单内且已启用的每个背包堆叠上绘制一个小绿点。\r\n已在清单中但未勾选的物品不会显示绿点，因为它不会被上架。");

      var duringAr = c.AutoMarketDuringAutoRetainer;
      if (!AutoRetainerIPC.Installed) ImGui.BeginDisabled();
      if (MarketChrome.Toggle("在 AutoRetainer 雇员探险期间运行", ref duringAr)) { c.AutoMarketDuringAutoRetainer = duringAr; c.Save(); }
      if (!AutoRetainerIPC.Installed) ImGui.EndDisabled();
      TipAlways(AutoRetainerIPC.Installed
        ? "当 AutoRetainer 轮到某名雇员（多雇员模式 / 探险）时，先让它完成自己的工作，再接管该雇员：上架物品、匹配价格，然后交还。\r\n只处理已启用的雇员（见“雇员与快捷键”页）。"
        : "未安装或未加载 AutoRetainer。");

      var inSweep = c.AutoMarketInPinchAllSweep;
      if (MarketChrome.Toggle("纳入“自动上架”批量处理", ref inSweep)) { c.AutoMarketInPinchAllSweep = inSweep; c.Save(); }
      Tip("雇员列表上的“自动上架”按钮会先为所有已启用雇员上架物品，再逐项调价。关闭后，该按钮只进行调价。");

      var msgs = c.ShowAutoMarketMessages;
      if (MarketChrome.Toggle("聊天栏消息", ref msgs)) { c.ShowAutoMarketMessages = msgs; c.Save(); }

      var enrollThreshold = c.AutoEnrollBagFreeThreshold;
      if (IntField("背包空闲时自动加入", "##enrollThreshold", ref enrollThreshold))
      {
        c.AutoEnrollBagFreeThreshold = Math.Clamp(enrollThreshold, 0, 140);
        c.Save();
      }
      Tip("0 = 关闭。AutoRetainer 多角色模式完成该角色的雇员流程后，如果四个背包的空闲格数低于此值，"
          + "会把背包中尚未列入的可上架物品自动加入自动上架清单（物品与品质分别作为条目）。\n"
          + "已在清单中的条目（包括已停用的）和保护名单中的物品不会被改动；本功能不会直接上架、调价或出售物品。");
    });

    MarketChrome.Card("stock", () =>
    {
      MarketChrome.CardHeader("库存来源与上架", "物品从哪里取用、新挂单如何定价，以及找不到新挂单时的处理方式。");
      var src = (int)c.AutoMarketSource;
      if (ComboField("库存来源", "##source", ref src, ["仅背包", "仅雇员背包", "背包 + 雇员背包"])) { c.AutoMarketSource = (StockSource)src; c.Save(); }
      Tip("可从哪些位置取用物品；也可在上方表格中按物品单独覆盖。");

      var retFirst = c.AutoMarketPreferRetainerStockFirst;
      if (MarketChrome.Toggle("优先使用雇员库存", ref retFirst)) { c.AutoMarketPreferRetainerStockFirst = retFirst; c.Save(); }
      Tip("先出售雇员自己背包中的物品（探险战利品），再动用你的背包。");

      var partial = c.AutoMarketListPartialStacks;
      if (MarketChrome.Toggle("上架不足一组的堆叠", ref partial)) { c.AutoMarketListPartialStacks = partial; c.Save(); }
      Tip("如果剩余数量不足一个完整挂单，也把现有数量全部上架。关闭后，只上架达到单次上限的数量。");

      var pm = (int)c.AutoMarketPriceMode;
      if (ComboField("新挂单定价方式", "##pricemode", ref pm, ["先挂占位价，再比对布告板", "优先使用 Universalis（失败则占位价）"])) { c.AutoMarketPriceMode = (NewListingPriceMode)pm; c.Save(); }
      Tip("占位价：先以离谱的高价挂出，再立刻对该栏位执行常规比价（比价）。\r\n" +
          "优先使用 Universalis：上架前先向 Universalis 查询数据中心的最低价，让物品直接带价上架；无数据时回退到占位价流程。");

      var reserve = c.AutoMarketReserveSlots;
      if (IntField("预留栏位", "##reserve", ref reserve)) { c.AutoMarketReserveSlots = Math.Clamp(reserve, 0, 19); c.Save(); }
      Tip("在雇员最多 20 个市场栏位中，留出指定数量供手动上架。");

      var pinchAll = c.AutoMarketPinchAllAfter;
      if (MarketChrome.Toggle("上架后重新定价全部挂单", ref pinchAll)) { c.AutoMarketPinchAllAfter = pinchAll; c.Save(); }
      Tip("关闭（默认）：上架后只给新挂单定价，速度快得多。\n开启：同时重新定价该雇员的全部挂单（等同“自动调价”），每个已有挂单会多花几秒。");

      if (!c.AutoMarketPinchAllAfter)
      {
        var fb = (int)c.AutoMarketPinchFallback;
        if (ComboField("找不到新挂单时", "##pinchfallback", ref fb,
              ["重新定价全部挂单", "保留占位价并提醒我", "只重新定价自动上架条目"]))
        { c.AutoMarketPinchFallback = (PinchFallbackMode)fb; c.Save(); }
        Tip("自动上架会读取你的出售列表来定位新挂单，正常不会遇到此项。\n" +
            "万一遇到：\n" +
            "重新定价全部挂单（默认）：不会留下无法出售的挂单，但你没有要求处理的挂单也会被重新定价。\n" +
            "保留占位价：其他挂单不受影响，但新挂单会停在 999,999,999 金币，直到你手动改价或运行“自动调价”才可能卖出。\n" +
            "只重新定价自动上架条目：只处理下方清单中物品的挂单，你手动挂出的其他物品绝不会被改动。");
      }

      var sortIdx = (int)c.AutoMarketSortMode;
      if (ComboField("上架优先顺序", "##sortmode", ref sortIdx, ["清单顺序", "价格从低到高", "卖得最快优先", "价格从高到低"]))
      { c.AutoMarketSortMode = (MarketSortMode)sortIdx; c.Save(); }
      Tip("当雇员的空闲市场栏位放不下自动上架清单上的全部物品时，由此决定谁先占用栏位。\r\n"
          + "卖得最快优先（默认）：一次 Universalis 查询会按每日成交速度排序，把栏位给真正卖得动的物品。\r\n"
          + "价格从低到高 / 从高到低：同一查询结果，改按当前布告板价格排序。\r\n"
          + "清单顺序：按下方表格的顺序，即旧版行为。\r\n"
          + "Universalis 没有新鲜数据的物品保持清单位置并排在最后；查询失败不会改变现有排序。");
    });

    MarketChrome.Card("value_gate", () =>
    {
      MarketChrome.CardHeader("价值门槛", "低价值库存改走 NPC 出售路线，不再占用市场栏位。");
      var gate = c.AutoMarketValueGateEnabled;
      if (MarketChrome.Toggle("仅上架总价值高于以下数值的物品", ref gate)) { c.AutoMarketValueGateEnabled = gate; c.Save(); }
      var threshold = (int)Math.Min(c.AutoMarketValueGateThresholdGil, int.MaxValue);
      var thresholdChanged = MarketChrome.Field("价值门槛", width => MarketChrome.IntInput("##gatethreshold", ref threshold, width, 0), "金币，已扣手续费");
      if (thresholdChanged) { c.AutoMarketValueGateThresholdGil = Math.Max(threshold, 0); c.Save(); }
      Tip("上架前，自动上架会用当前 Universalis 价格检查每个已启用物品。若某物品全部可售库存的总价值"
          + "（当前布告板价 × 可售数量，扣除市场 5% 手续费）等于或低于此数值，就改走 NPC 出售路线——仅限 NQ、非装备且道具表标记为可出售给 NPC 的物品；雇员会在同一流程中把它们卖给 NPC。\r\n"
          + "能换回的是 NPC 收购价（出售窗口自动填入的数值），通常远低于布告板价；拿不准时请把门槛调低。\r\n"
          + "Universalis 无法确定的物品仍会正常上架（0.2.8.0）：没有数据、数据早于下方的新鲜度窗口，或没有对应品质的挂单。挂单由常规定价流程处理（默认通过“自动调价”读取实时布告板），绝不会凭未确认价格回收或卖给 NPC；只有本服的新鲜价格才能触发，数据中心价格永远不行。开启“使用 Universalis 数据中心价格”后，所有价格都是数据中心价，因此完全不会触发回收或 NPC 出售。凭猜测卖给 NPC 无法撤销，而挂到市场可以。\r\n"
          + "0 = 该开关不起作用。");

      if (c.AutoMarketValueGateEnabled)
      {
        var gateFresh = c.AutoMarketGateFreshnessHours;
        var freshChanged = MarketChrome.Field("仅采用晚于以下时长的门槛估价", width => MarketChrome.SliderInt("###sliderGateFreshness", ref gateFresh, 1, 168, width, " 小时"));
        if (freshChanged) { c.AutoMarketGateFreshnessHours = Math.Clamp(gateFresh, 1, 168); c.Save(); }
        Tip("Universalis 数据来自玩家众包，存在延迟。早于此时长的价格不会阻止物品上架，仍按正常流程上架。逻辑与“自动调价”预检的新鲜度窗口相同。");
      }
    });

    MarketChrome.Card("inventory_panel", () => DrawInventoryPanelCard(c));

    MarketChrome.Card("category_routing", () => DrawCategoryRouting(c));
    MarketChrome.Card("quarantined_moves", DrawQuarantinedMoves);
    MarketChrome.Card("protected_items", () => DrawProtectedItemsCard(c));
    MarketChrome.Card("add_item", () => DrawAddItem(c));

    if (c.AutoMarketItems.Count == 0)
    {
      MarketChrome.Notice("空 · 请在上方搜索，或在背包中右键物品并选择“添加到自动上架”。", UiState.Empty);
      return;
    }

    MarketChrome.Card("entries", () => DrawEntriesTable(c));
  }

  /// <summary>
  /// The docked panel's settings (0.2.8.25): the panel itself lists only the marketable bag stacks, so
  /// where it sits, whether it stays open, the status and category filters that narrow it, the counts
  /// and the bulk add/remove live here. Every control writes the same saved key the panel's own
  /// controls wrote (AutoMarketPanelDock / Pinned / Status / Category); the bulk actions plan through
  /// <see cref="AutoMarketPanelModel.PlanSettingsBulk"/> over the panel's own rows and confirm first.
  /// </summary>
  private void DrawInventoryPanelCard(Configuration c)
  {
    List<AutoMarketPanelModel.Row>? all = null;
    var unreadable = BagSource is null;
    if (BagSource is not null)
    {
      try
      {
        all = AutoMarketBagView.ReadRows(BagSource, c);
      }
      catch (Exception)
      {
        unreadable = true; // the card must never take the window down; the notice below says why the counts are missing
      }
    }

    var counts = all is null ? new AutoMarketPanelModel.Counts(0, 0, 0, 0) : AutoMarketPanelModel.Count(all);
    MarketChrome.CardHeader("库存面板", "库存窗口旁的清单面板会列出背包中可上架的堆叠。位置、显示内容以及批量编辑都在这里设置。",
      all is null ? null : $"{counts.OnList} 项在清单中 · {counts.NotListed} 项未加入");

    var dock = c.AutoMarketPanelDock;
    if (MarketChrome.Toggle("停靠到库存窗口", ref dock)) { c.AutoMarketPanelDock = dock; c.Save(); }
    Tip("把面板放在库存窗口旁（右侧有空间就放右侧，否则放左侧）。关闭后，面板会悬浮在你上次拖动到的位置，打开或关闭背包也不会影响它。");

    if (dock)
    {
      var pinned = c.AutoMarketPanelPinned;
      if (MarketChrome.Toggle("库存窗口关闭后保持面板打开", ref pinned)) { c.AutoMarketPanelPinned = pinned; c.Save(); }
      Tip("关闭（默认）：面板随库存窗口一起打开和关闭。\r\n开启：库存窗口关闭后面板仍保留，需手动关闭或使用 /lmc panel。");
    }

    if (all is null)
    {
      MarketChrome.RowsDone();
      MarketChrome.Notice(unreadable && BagSource is not null
        ? "失败 · 目前无法读取背包。"
        : "需要设置 · 库存服务不可用。", unreadable && BagSource is not null ? UiState.Failed : UiState.NeedsSetup);
      return;
    }

    var statusIdx = (int)AutoMarketPanelModel.ResolveVisibleStatus(c.AutoMarketPanelStatus);
    if (ComboField("状态", "##lmcPanelStatus", ref statusIdx, ["全部", "清单中", "未加入", "已排除"]))
    {
      c.AutoMarketPanelStatus = (AutoMarketPanelModel.StatusFilter)statusIdx;
      c.Save();
    }
    Tip("显示全部可上架堆叠、仅显示已加入自动上架清单的堆叠、仅显示尚未加入的堆叠，或仅显示被快速排除出分类分配的堆叠。此设置会跨会话保留。");

    var categories = AutoMarketPanelModel.PresentCategories(all);
    var labels = new List<string> { "所有分类" };
    labels.AddRange(categories.Select(catId => $"{ItemNameResolver.GetSearchCategoryName(catId)} ({catId})"));
    var shownCategory = AutoMarketPanelModel.ResolveVisibleCategory(c.AutoMarketPanelCategory, categories);
    var catIdx = shownCategory == 0 ? 0 : Math.Max(0, categories.IndexOf(shownCategory) + 1);
    if (ComboField("分类", "##lmcPanelCategory", ref catIdx, [.. labels]))
    {
      if (catIdx == 0)
      {
        c.AutoMarketPanelCategory = 0;
      }
      else
      {
        var catId = categories[catIdx - 1];
        c.AutoMarketPanelCategory = catId;
      }
      c.Save();
    }
    Tip("只显示属于该市场分类的堆叠。此设置会跨会话保留；如果当前背包中没有该分类的物品，下拉框会暂时显示“所有分类”，重新选择后生效。");

    MarketChrome.StatCards(
      new MarketChrome.Stat("清单中", counts.OnList.ToString(), "已有自动上架条目的背包分组"),
      new MarketChrome.Stat("未加入", counts.NotListed.ToString(), "可添加的可上架分组"),
      new MarketChrome.Stat("已排除", counts.Excluded.ToString(), "不参与分类分配的条目"));

    var bulk = AutoMarketPanelModel.PlanSettingsBulk(all, c.AutoMarketPanelStatus, c.AutoMarketPanelCategory, c.AutoMarketProtectedItemIds);
    _panelBulk = bulk;
    var narrowed = AutoMarketPanelModel.ResolveVisibleStatus(c.AutoMarketPanelStatus) != AutoMarketPanelModel.StatusFilter.All || shownCategory != 0;
    var addLabel = narrowed ? $"添加当前显示的全部（{bulk.Adds.Count}）" : $"添加背包中全部可上架堆叠（{bulk.Adds.Count}）";
    var removeLabel = narrowed ? $"移除当前显示的全部（{bulk.Removes.Count}）" : $"移除全部（{bulk.Removes.Count}）";
    var width = MarketChrome.Avail();
    var sideBySide = MarketChrome.ButtonWidth(addLabel) + MarketChrome.ButtonWidth(removeLabel) + 8 <= width;
    var each = sideBySide ? (width - 8) / 2f : width;
    if (MarketChrome.Button(addLabel, each))
      _pendingPanelPopup = 2;
    Tip("把背包中所有尚未加入自动上架清单的可上架堆叠加入清单（默认设置、已启用），效果与库存右键菜单的“添加到自动上架”相同。上方的状态与分类筛选会缩小处理范围，执行前会先请你确认。");
    if (sideBySide)
      ImGui.SameLine(0, 8);
    if (MarketChrome.Button(removeLabel, each))
      _pendingPanelPopup = 3;
    Tip("把背包中所有已加入自动上架清单的堆叠从清单中移除。上方的状态与分类筛选会缩小处理范围，执行前会先请你确认。");
  }

  /// <summary>The two bulk confirmations, at window scope so OpenPopup and BeginPopupModal share an id stack (harness case 162/179).</summary>
  private void DrawPanelModals()
  {
    var c = Plugin.Configuration;
    var bulk = _panelBulk;
    if (_pendingPanelPopup == 2)
      ImGui.OpenPopup("添加全部可上架堆叠？");
    else if (_pendingPanelPopup == 3)
      ImGui.OpenPopup("移除全部可上架堆叠？");
    _pendingPanelPopup = 0;
    if (bulk is null)
      return;

    MarketChrome.PushModalStyle("添加全部可上架堆叠？");
    var keepAdd = true;
    if (MarketChrome.ModalBegan(ImGui.BeginPopupModal("添加全部可上架堆叠？", ref keepAdd, MarketChrome.ModalFlags), "添加全部可上架堆叠？", 320))
    {
      ImGui.TextWrapped($"现在将 {bulk.Adds.Count} 个物品添加到自动上架清单吗？");
      MarketChrome.Secondary("新条目使用默认设置（启用，单次数量 = 市场允许上限）。");
      switch (MarketChrome.ModalButtons("添加", "取消", false))
      {
        case 1:
          foreach (var (id, hq) in bulk.Adds)
          {
            // The plan is one frame old; a context-menu protection may have arrived since.
            if (!c.IsAutoMarketProtected(id))
              c.GetOrAddAutoMarketItem(id, hq);
          }
          c.Save();
          ImGui.CloseCurrentPopup();
          break;
        case 2:
          ImGui.CloseCurrentPopup();
          break;
      }
      MarketChrome.EndModal();
    }

    MarketChrome.PushModalStyle("移除全部可上架堆叠？");
    var keepRemove = true;
    if (MarketChrome.ModalBegan(ImGui.BeginPopupModal("移除全部可上架堆叠？", ref keepRemove, MarketChrome.ModalFlags), "移除全部可上架堆叠？", 320))
    {
      ImGui.TextWrapped($"现在将 {bulk.Removes.Count} 个物品从自动上架清单中移除吗？");
      MarketChrome.Secondary("自动上架将完全不再处理这些物品。这不会取消雇员身上已经挂出的商品。");
      switch (MarketChrome.ModalButtons("移除", "取消", true))
      {
        case 1:
          foreach (var (id, hq) in bulk.Removes)
          {
            var entry = c.GetAutoMarketItem(id, hq);
            if (entry != null)
              c.AutoMarketItems.Remove(entry);
          }
          c.Save();
          ImGui.CloseCurrentPopup();
          break;
        case 2:
          ImGui.CloseCurrentPopup();
          break;
      }
      MarketChrome.EndModal();
    }
  }

  private void DrawProtectedItemsCard(Configuration c)
  {
    var protectedIds = c.AutoMarketProtectedItemIds;
    MarketChrome.CardHeader("自动上架保护名单",
      "名单中的物品永远不会被自动上架。加入保护会同时移除该物品所有品质的现有条目。",
      $"{protectedIds.Count} 项受保护");

    ImGui.SetNextItemWidth(MarketChrome.Avail());
    ImGui.InputTextWithHint("##protectSearch", "搜索可上架物品并加入保护名单", ref _protectSearch, 64);
    MarketChrome.RowsDone();
    if (_protectSearch != _protectLastSearch)
    {
      _protectLastSearch = _protectSearch;
      _protectSearchResults = _protectSearch.Length >= 2
        ? SearchItems(_protectSearch).Where(x => !c.IsAutoMarketProtected(x.Id)).ToList()
        : [];
    }

    if (_protectSearchResults.Count > 0)
    {
      const float rowH = 32f;
      var shown = Math.Min(6, _protectSearchResults.Count);
      ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ShellBar);
      ImGui.PushStyleColor(ImGuiCol.Border, Theme.SurfaceBorder);
      ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
      ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0));
      ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, 0.5f));
      var open = ImGui.BeginChild("##protectSearchResults", new Vector2(MarketChrome.Avail(), (shown * rowH) + 24), true);
      ImGui.PopStyleVar(3);
      ImGui.PopStyleColor(2);
      if (open)
      {
        foreach (var (id, name, _) in _protectSearchResults)
        {
          var rowLabel = MarketChrome.FitTextKeepSuffix(name, "  [加入保护]", ImGui.GetContentRegionAvail().X - 24f);
          if (!ImGui.Selectable($"{rowLabel}##protect{id}", false, ImGuiSelectableFlags.None, new Vector2(0, rowH)))
            continue;

          c.ProtectAutoMarketItem(id);
          c.Save();
          _protectSearch = string.Empty;
          _protectLastSearch = string.Empty;
          _protectSearchResults = [];
          break;
        }
      }
      ImGui.EndChild();
    }

    if (protectedIds.Count == 0)
    {
      MarketChrome.Secondary("保护名单为空。可在上方搜索，或在背包中右键物品选择“加入自动上架保护名单”。");
      return;
    }

    uint unprotectId = 0;
    var width = MarketChrome.Avail();
    var buttonW = MathF.Max(88, MarketChrome.ButtonWidth("取消保护"));
    foreach (var itemId in protectedIds.ToList())
    {
      ImGui.PushID($"protectitem{itemId}");
      var name = ItemNameResolver.GetItemName(itemId);
      var label = MarketChrome.FitTextKeepSuffix(name, "", MathF.Max(1, width - buttonW - 12f));
      ImGui.AlignTextToFramePadding();
      ImGui.TextUnformatted(label);
      if (ImGui.IsItemHovered())
        ImGui.SetTooltip($"{name}\n物品 ID：{itemId}");
      ImGui.SameLine(width - buttonW);
      if (ImGui.Button("取消保护", new Vector2(buttonW, MarketChrome.Control)))
        unprotectId = itemId;
      ImGui.PopID();
    }
    if (unprotectId != 0)
    {
      c.UnprotectAutoMarketItem(unprotectId);
      c.Save();
    }
  }

  private void DrawAddItem(Configuration c)
  {
    MarketChrome.CardHeader("添加物品", "搜索可上架物品表，或使用库存物品的右键菜单。保护名单中的物品不会出现在这里。");
    ImGui.SetNextItemWidth(MarketChrome.Avail());
    ImGui.InputTextWithHint("##search", "输入物品名称（或在背包中右键物品）", ref _search, 64);
    MarketChrome.RowsDone();
    MarketChrome.Toggle("HQ（高品质）##addhq", ref _searchHq);
    Tip("添加 HQ 版本。HQ 与 NQ 是彼此独立的条目。");

    if (_search != _lastSearch || _searchResults.Any(x => c.IsAutoMarketProtected(x.Id)))
    {
      _lastSearch = _search;
      _searchResults = _search.Length >= 2
        ? SearchItems(_search).Where(x => !c.IsAutoMarketProtected(x.Id)).ToList()
        : [];
    }

    if (_searchResults.Count == 0)
      return;

    ImGui.Dummy(new Vector2(0, 4));
    const float rowH = 32f;
    var shown = Math.Min(6, _searchResults.Count);
    ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.ShellBar);
    ImGui.PushStyleColor(ImGuiCol.Border, Theme.SurfaceBorder);
    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0));
    ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, 0.5f));
    var open = ImGui.BeginChild("##searchResults", new Vector2(MarketChrome.Avail(), (shown * rowH) + 24), true);
    ImGui.PopStyleVar(3);
    ImGui.PopStyleColor(2);
    if (open)
    {
      foreach (var (id, name, canHq) in _searchResults)
      {
        var hq = _searchHq && canHq;
        var already = c.GetAutoMarketItem(id, hq) != null;
        var tail = (hq ? MarketChrome.HqMark : "") + (already ? "  [已在清单]" : "");
        var rowLabel = MarketChrome.FitTextKeepSuffix(name + tail, tail, ImGui.GetContentRegionAvail().X - 24f);
        if (ImGui.Selectable($"{rowLabel}##add{id}", false, ImGuiSelectableFlags.None, new Vector2(0, rowH)))
        {
          c.GetOrAddAutoMarketItem(id, hq);
          c.Save();
          _search = string.Empty;
          _lastSearch = string.Empty;
          _searchResults = [];
          break;
        }
      }
    }
    ImGui.EndChild();
  }

  private void DrawEntriesTable(Configuration c)
  {
    var asked = new AutoMarketEntriesFilter.Criteria(
      _entriesText, (AutoMarketEntriesFilter.StateFilter)_entriesState, (AutoMarketEntriesFilter.QualityFilter)_entriesQuality, _entriesCategory);
    if (_entriesView.Refresh(c.AutoMarketItems, asked, ItemNameResolver.GetItemName, ItemNameResolver.SearchCategoryId, ItemNameResolver.GetSearchCategoryName))
      LogEntriesFilter();
    var rows = _entriesView.Rows;
    var effective = _entriesView.Effective;
    if (effective.CategoryId != _entriesCategory)
      _entriesCategory = effective.CategoryId; // the category left the list: the filter reads Any, never a hidden empty list

    MarketChrome.CardHeader(
      "自动上架条目",
      "按物品的开关与限制保持原有保存方式。",
      AutoMarketEntriesFilter.CountText(effective, rows.Count, _entriesView.Total));
    DrawEntriesFilterBar();
    if (rows.Count == 0)
    {
      MarketChrome.Secondary("没有条目符合当前搜索与筛选条件。请清空搜索框，或把快捷筛选改回“全部”。");
      return;
    }

    AutoMarketItem? remove = null;
    var avail = MarketChrome.Avail();
    if (avail < 960)
    {
      DrawEntryCards(c, avail, rows);
      return;
    }
    var flags = ImGuiTableFlags.None;
    var frozenHeight = MarketChrome.FrozenTableHeight(rows.Count);
    if (frozenHeight > 0)
      flags |= ImGuiTableFlags.ScrollY;
    if (MarketChrome.BeginTable("##autoMarketTable", 10, flags, new Vector2(avail, frozenHeight)))
    {
      if (frozenHeight > 0)
        ImGui.TableSetupScrollFreeze(0, 1);
      ImGui.TableSetupColumn("启用", ImGuiTableColumnFlags.WidthFixed, 44f);
      ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch);
      ImGui.TableSetupColumn("跳过分配", ImGuiTableColumnFlags.WidthFixed, 84f);
      ImGui.TableSetupColumn("每组数量", ImGuiTableColumnFlags.WidthFixed, 72f);
      ImGui.TableSetupColumn("背包保留", ImGuiTableColumnFlags.WidthFixed, 72f);
      ImGui.TableSetupColumn("雇员保留", ImGuiTableColumnFlags.WidthFixed, 72f);
      ImGui.TableSetupColumn("每雇员上限", ImGuiTableColumnFlags.WidthFixed, 72f);
      ImGui.TableSetupColumn("来源", ImGuiTableColumnFlags.WidthFixed, 108f);
      ImGui.TableSetupColumn("固定价", ImGuiTableColumnFlags.WidthFixed, 82f);
      ImGui.TableSetupColumn("移除", ImGuiTableColumnFlags.WidthFixed, 64f);
      MarketChrome.TableHeader(("启用", false), ("物品", false), ("跳过分配", false), ("每组数量", false), ("背包保留", false), ("雇员保留", false), ("每雇员上限", false), ("来源", false), ("固定价", false), ("", false));

      // 1,300+ entries: only the rows in view are built (the rows are uniform height).
      var clipper = ImGui.ImGuiListClipper();
      clipper.Begin(rows.Count);
      while (clipper.Step())
      {
        for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
        {
          var entry = rows[i];
          ImGui.PushID(entry.Key);
          ImGui.TableNextRow();

          ImGui.TableNextColumn();
          var on = entry.Enabled;
          if (MarketChrome.Toggle("##on", ref on)) { entry.Enabled = on; c.Save(); }

          ImGui.TableNextColumn();
          ImGui.AlignTextToFramePadding();
          MarketChrome.CellText(MarketChrome.ItemLabel(ItemNameResolver.GetItemName(entry.ItemId), entry.HQ), null, entry.HQ ? MarketChrome.HqMark : "");
          if (ImGui.IsItemHovered()) ImGui.SetTooltip($"物品 ID：{entry.ItemId}  单格堆叠上限 {ItemNameResolver.MaxStack(entry.ItemId)}");

          ImGui.TableNextColumn();
          var skipRouting = entry.ExcludeFromCategoryRouting;
          if (MarketChrome.Toggle("##skiprouting", ref skipRouting)) { entry.ExcludeFromCategoryRouting = skipRouting; c.Save(); }
          Tip("使该物品不参与分类分配。它仍会照常从当前所在位置在所有雇员处出售，不受上方任何分类分配规则影响。");

          ImGui.TableNextColumn();
          ImGui.SetNextItemWidth(-1);
          var stack = entry.StackSize;
          var listingCap = LazyMarketCompanion.AutoMarket.MarketListingCap.For((int)ItemNameResolver.MaxStack(entry.ItemId));
          if (ImGui.InputInt("##stack", ref stack, 0, 0)) { entry.StackSize = Math.Clamp(stack, 0, listingCap); c.Save(); }
          if (ImGui.IsItemHovered()) ImGui.SetTooltip($"每个挂单的数量。0 = 市场允许上限（{listingCap}）。该物品每个挂单最多可放 {listingCap} 个，超出会被截断为该值。");

          ImGui.TableNextColumn();
          ImGui.SetNextItemWidth(-1);
          var keepB = entry.KeepInBags;
          if (ImGui.InputInt("##keepb", ref keepB, 0, 0)) { entry.KeepInBags = Math.Max(keepB, 0); c.Save(); }
          if (ImGui.IsItemHovered()) ImGui.SetTooltip("背包内少于该数量时不再出售。");

          ImGui.TableNextColumn();
          ImGui.SetNextItemWidth(-1);
          var keepR = entry.KeepInRetainer;
          if (ImGui.InputInt("##keepr", ref keepR, 0, 0)) { entry.KeepInRetainer = Math.Max(keepR, 0); c.Save(); }
          if (ImGui.IsItemHovered()) ImGui.SetTooltip("雇员背包内少于该数量时不再出售。");

          ImGui.TableNextColumn();
          ImGui.SetNextItemWidth(-1);
          var max = entry.MaxListingsPerRetainer;
          if (ImGui.InputInt("##max", ref max, 0, 0)) { entry.MaxListingsPerRetainer = Math.Max(max, 0); c.Save(); }
          if (ImGui.IsItemHovered()) ImGui.SetTooltip("同一雇员同时最多挂出的该物品数量（已有挂单计入）。0 = 不限制。");

          ImGui.TableNextColumn();
          var srcIdx = entry.SourceOverride.HasValue ? (int)entry.SourceOverride.Value + 1 : 0;
          if (MarketChrome.Combo("##src", ref srcIdx, ["（全局）", "背包", "雇员", "两者"], ImGui.GetContentRegionAvail().X))
          {
            entry.SourceOverride = srcIdx == 0 ? null : (StockSource)(srcIdx - 1);
            c.Save();
          }

          ImGui.TableNextColumn();
          ImGui.SetNextItemWidth(-1);
          var fixedPrice = entry.FixedPrice;
          if (ImGui.InputInt("##fixed", ref fixedPrice, 0, 0)) { entry.FixedPrice = Math.Max(fixedPrice, 0); c.Save(); }
          if (ImGui.IsItemHovered()) ImGui.SetTooltip("直接按该单价上架，不进行匹配。0 = 按布告板匹配。");

          ImGui.TableNextColumn();
          if (ImGui.Button("移除"))
            remove = entry;

          ImGui.PopID();
        }
      }
      clipper.End();
      clipper.Destroy();

      ImGui.EndTable();
    }

    // A removal takes effect after the rows are drawn and the filtered list is rebuilt on the NEXT frame, so
    // no row shifts under the cursor within one frame. Only that entry leaves the config.
    if (remove != null)
    {
      c.AutoMarketItems.Remove(remove);
      c.Save();
    }
  }

  /// <summary>
  /// The search box and quick filters above the entries list: a text box with a clear button, then On/Off,
  /// HQ/NQ and category combos. One row when wide, two when narrow. Window state only (never saved).
  /// </summary>
  private void DrawEntriesFilterBar()
  {
    const float gap = 8f;
    var avail = MarketChrome.Avail();
    var h = ImGui.GetFrameHeight();
    var narrow = avail < 640f;
    var comboW = narrow ? (avail - (2 * gap)) / 3f : MathF.Min(180f, MathF.Max(120f, avail * 0.15f));
    var textW = narrow ? avail - h - gap : avail - h - gap - ((3 * comboW) + (3 * gap));

    ImGui.SetNextItemWidth(MathF.Max(80f, textW));
    ImGui.InputTextWithHint("##entriesFilter", "筛选清单：输入物品名称的一部分", ref _entriesText, 64);
    ImGui.SameLine(0, gap);
    if (_entriesText.Length > 0)
    {
      if (ImGui.Button("X##entriesClear", new Vector2(h, h)))
        _entriesText = string.Empty;
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("清空搜索框");
    }
    else
    {
      ImGui.Dummy(new Vector2(h, h));
    }

    if (!narrow)
      ImGui.SameLine(0, gap);

    // category choices: rebuilt only when the list was rebuilt (names come from the item-category sheet)
    if (_entriesCategoryNamesAt != _entriesView.Recomputes)
    {
      _entriesCategoryNames = ["所有分类", .. _entriesView.Categories.Select(ItemNameResolver.GetSearchCategoryName)];
      _entriesCategoryNamesAt = _entriesView.Recomputes;
    }

    MarketChrome.Combo("##entriesState", ref _entriesState, EntriesStateItems, comboW);
    Tip("只显示“启用”列中已开启（或已关闭）的条目。");
    ImGui.SameLine(0, gap);
    MarketChrome.Combo("##entriesQuality", ref _entriesQuality, EntriesQualityItems, comboW);
    Tip("HQ 与 NQ 是彼此独立的条目，这里只显示其中一种。");
    ImGui.SameLine(0, gap);
    var catIndex = 0;
    for (var i = 0; i < _entriesView.Categories.Count; i++)
      if (_entriesView.Categories[i] == _entriesCategory)
        catIndex = i + 1;
    if (MarketChrome.Combo("##entriesCategory", ref catIndex, _entriesCategoryNames, comboW))
      _entriesCategory = catIndex == 0 || catIndex > _entriesView.Categories.Count ? 0u : _entriesView.Categories[catIndex - 1];
    Tip("只显示某一个市场分类（可选分类来自当前清单）。");
    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 6));
  }

  /// <summary>One log line per filter change, so a passive log read shows the filter ran and what it matched.</summary>
  private void LogEntriesFilter()
  {
    var effective = _entriesView.Effective;
    if (effective == _entriesLogged)
      return; // rebuilt for a list change, not a filter change
    _entriesLogged = effective;
    Svc.Log.Information(AutoMarketEntriesFilter.LogLine(
      effective,
      effective.CategoryId == 0 ? string.Empty : ItemNameResolver.GetSearchCategoryName(effective.CategoryId),
      _entriesView.Rows.Count,
      _entriesView.Total));
  }

  /// <summary>Narrow layout of the entries table: one card per entry, the same edits with the same clamps.</summary>
  private void DrawEntryCards(Configuration c, float avail, IReadOnlyList<AutoMarketItem> rows)
  {
    const float pad = 12f;
    AutoMarketItem? remove = null;
    var line = MarketChrome.Control;
    var sub = MarketChrome.LineHeight(Theme.SecondaryScale);
    var inner = avail - (2 * pad);
    var half = (inner - 8) / 2f;
    var wrapWidth = inner - (44 + 10);
    if (MathF.Abs(wrapWidth - _cardNameWidth) > 0.5f)
    {
      _cardNameLines.Clear();
      _cardNameWidth = wrapWidth;
    }
    for (var i = 0; i < rows.Count; i++)
    {
      var entry = rows[i];
      var cardPos = ImGui.GetCursorScreenPos();
      if (!_cardNameLines.TryGetValue(entry.Key, out var lineCount))
      {
        var cardName = $"{ItemNameResolver.GetItemName(entry.ItemId)}{(entry.HQ ? " (HQ)" : "")}";
        lineCount = MarketChrome.WrapText(cardName, wrapWidth, 1f, 2, entry.HQ ? MarketChrome.HqMark : "").Count;
        _cardNameLines[entry.Key] = lineCount;
      }
      var cardHeight = pad + MathF.Max(line, lineCount * MarketChrome.LineHeight()) + (4 * (8 + line)) + pad;
      if (!ImGui.IsRectVisible(cardPos, cardPos + new Vector2(avail, cardHeight + 8)))
      {
        ImGui.Dummy(new Vector2(avail, cardHeight + 8)); // out of view: same height, nothing built
        continue;
      }
      ImGui.PushID(entry.Key);
      var pos = cardPos;
      var draw = ImGui.GetWindowDrawList();
      var name = $"{ItemNameResolver.GetItemName(entry.ItemId)}{(entry.HQ ? " (HQ)" : "")}";
      var left = pos.X + pad + 44 + 10;
      var nameLines = MarketChrome.WrapText(name, pos.X + pad + inner - left, 1f, 2, entry.HQ ? MarketChrome.HqMark : "");
      var nameH = MathF.Max(line, nameLines.Count * MarketChrome.LineHeight());
      var height = pad + nameH + (4 * (8 + line)) + pad;
      draw.AddRectFilled(pos, pos + new Vector2(avail, height), Theme.Pack(Theme.ShellBar), 8f);
      draw.AddRect(pos, pos + new Vector2(avail, height), Theme.Pack(Theme.SurfaceBorder with { W = 0.7f }), 8f);
      var x = pos.X + pad;
      var y = pos.Y + pad;

      ImGui.SetCursorScreenPos(new Vector2(x, y + ((nameH - line) / 2f)));
      var on = entry.Enabled;
      if (MarketChrome.Toggle("##on", ref on)) { entry.Enabled = on; c.Save(); }
      var textTop = y + ((nameH - (nameLines.Count * MarketChrome.LineHeight())) / 2f);
      for (var li = 0; li < nameLines.Count; li++)
        MarketChrome.DrawText(draw, new Vector2(left, textTop + (li * MarketChrome.LineHeight())), nameLines[li], Theme.TextPrimary);
      ImGui.SetCursorScreenPos(new Vector2(left, y));
      ImGui.Dummy(new Vector2(MathF.Max(1, pos.X + pad + inner - left), nameH));
      if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{name}\n物品 ID：{entry.ItemId}  单格堆叠上限 {ItemNameResolver.MaxStack(entry.ItemId)}");

      void Label(float lx, float ly, string text) =>
        MarketChrome.DrawText(draw, new Vector2(lx, ly + ((line - sub) / 2f)), text, Theme.TextSecondary, Theme.SecondaryScale);
      const float labelW = 74f;
      const float rightW = 84f;

      // row 2: stack | keep in bags
      y += nameH + 8;
      Label(x, y, "每组数量");
      ImGui.SetCursorScreenPos(new Vector2(x + labelW, y));
      ImGui.SetNextItemWidth(half - labelW);
      var stack = entry.StackSize;
      var listingCap = LazyMarketCompanion.AutoMarket.MarketListingCap.For((int)ItemNameResolver.MaxStack(entry.ItemId));
      if (ImGui.InputInt("##stack", ref stack, 0, 0)) { entry.StackSize = Math.Clamp(stack, 0, listingCap); c.Save(); }
      if (ImGui.IsItemHovered()) ImGui.SetTooltip($"每个挂单的数量。0 = 市场允许上限（{listingCap}）。该物品每个挂单最多可放 {listingCap} 个，超出会被截断为该值。");
      var rx = x + half + 8;
      Label(rx, y, "背包保留");
      ImGui.SetCursorScreenPos(new Vector2(rx + rightW, y));
      ImGui.SetNextItemWidth(half - rightW);
      var keepB = entry.KeepInBags;
      if (ImGui.InputInt("##keepb", ref keepB, 0, 0)) { entry.KeepInBags = Math.Max(keepB, 0); c.Save(); }
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("背包内少于该数量时不再出售。");

      // row 3: keep on retainer | max per retainer
      y += line + 8;
      Label(x, y, "雇员保留");
      ImGui.SetCursorScreenPos(new Vector2(x + labelW, y));
      ImGui.SetNextItemWidth(half - labelW);
      var keepR = entry.KeepInRetainer;
      if (ImGui.InputInt("##keepr", ref keepR, 0, 0)) { entry.KeepInRetainer = Math.Max(keepR, 0); c.Save(); }
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("雇员背包内少于该数量时不再出售。");
      Label(rx, y, "每雇员上限");
      ImGui.SetCursorScreenPos(new Vector2(rx + rightW, y));
      ImGui.SetNextItemWidth(half - rightW);
      var max = entry.MaxListingsPerRetainer;
      if (ImGui.InputInt("##max", ref max, 0, 0)) { entry.MaxListingsPerRetainer = Math.Max(max, 0); c.Save(); }
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("同一雇员同时最多挂出的该物品数量（已有挂单计入）。0 = 不限制。");

      // row 4: source | fixed price
      y += line + 8;
      Label(x, y, "来源");
      ImGui.SetCursorScreenPos(new Vector2(x + labelW, y));
      var srcIdx = entry.SourceOverride.HasValue ? (int)entry.SourceOverride.Value + 1 : 0;
      if (MarketChrome.Combo("##src", ref srcIdx, ["（全局）", "背包", "雇员", "两者"], half - labelW))
      {
        entry.SourceOverride = srcIdx == 0 ? null : (StockSource)(srcIdx - 1);
        c.Save();
      }
      Label(rx, y, "固定价");
      ImGui.SetCursorScreenPos(new Vector2(rx + rightW, y));
      ImGui.SetNextItemWidth(half - rightW);
      var fixedPrice = entry.FixedPrice;
      if (ImGui.InputInt("##fixed", ref fixedPrice, 0, 0)) { entry.FixedPrice = Math.Max(fixedPrice, 0); c.Save(); }
      if (ImGui.IsItemHovered()) ImGui.SetTooltip("直接按该单价上架，不进行匹配。0 = 按布告板匹配。");

      // row 5: skip routing switch and Remove
      y += line + 8;
      ImGui.SetCursorScreenPos(new Vector2(x, y));
      var skipRouting = entry.ExcludeFromCategoryRouting;
      if (MarketChrome.Toggle("##skiprouting", ref skipRouting)) { entry.ExcludeFromCategoryRouting = skipRouting; c.Save(); }
      Tip("使该物品不参与分类分配。它仍会照常从当前所在位置在所有雇员处出售，不受上方任何分类分配规则影响。");
      Label(x + 44 + 10, y, "跳过分配");
      var removeW = MathF.Max(72, MarketChrome.ButtonWidth("移除"));
      ImGui.SetCursorScreenPos(new Vector2(x + inner - removeW, y));
      if (ImGui.Button("移除", new Vector2(removeW, line)))
        remove = entry;

      ImGui.SetCursorScreenPos(pos);
      ImGui.Dummy(new Vector2(avail, height + 8));
      ImGui.PopID();
    }

    if (remove != null)
    {
      c.AutoMarketItems.Remove(remove);
      c.Save();
    }
  }

  /// <summary>
  /// One row per ItemSearchCategory currently represented among the Auto-Market list - not every
  /// category in the game, per the frozen design (Configuration.cs remarks on CategoryRetainerRules).
  /// Each combo defaults to "(any retainer)" and upserts/removes a CategoryRetainerRule on change.
  /// </summary>
  private static void DrawCategoryRouting(Configuration c)
  {
    MarketChrome.CardHeader("分类分配", "将整个市场分类指定给一名雇员。");
    Tip("将整个市场分类指定给一名雇员。自动上架只会在被分配的雇员处上架该分类的物品；在其他雇员处则保持原样，绝不出售给 NPC，也不会移动。每次批量处理都会把放错位置的已分配库存从当前雇员回收到背包，再把背包中属于该雇员的库存存入，并在末尾补跑一次存入流程，让回收的物品在同一次处理中回到所属雇员，无论市场栏位是否已满。下方表格中的“跳过分配”可让单个物品完全退出分类分配——它仍会照常从所在位置在所有雇员处出售。");

    var autoAssign = c.AutoAssignUnroutedCategories;
    if (MarketChrome.Toggle("自动分配尚未覆盖的分类", ref autoAssign))
    {
      c.AutoAssignUnroutedCategories = autoAssign;
      c.Save();
    }
    Tip("当批量处理发现背包中有已标记的自动上架库存，而它所属的市场分类在上方没有规则时，会将该分类分配给当前已启用、且已分配分类最少的雇员，并在同一轮中把库存移过去。新增的规则就是普通规则，可在上方重新指定或清除。");

    var categoryIds = c.AutoMarketItems
      .Select(e => ItemNameResolver.SearchCategoryId(e.ItemId))
      .Where(id => id != 0)
      .Distinct()
      .OrderBy(id => ItemNameResolver.GetSearchCategoryName(id))
      .ToList();

    if (categoryIds.Count == 0)
    {
      MarketChrome.Secondary("自动上架清单中还没有可上架分类。");
      return;
    }

    var retainerNames = c.LastKnownRetainerNames;
    foreach (var categoryId in categoryIds)
    {
      ImGui.PushID((int)categoryId + 900000);
      var rule = c.GetCategoryRetainerRule(categoryId);
      var options = new List<string> { "（任意雇员）" };
      options.AddRange(retainerNames);
      var currentIndex = rule == null ? 0 : Math.Max(0, options.IndexOf(rule.RetainerName));

      if (ComboField(ItemNameResolver.GetSearchCategoryName(categoryId), "##catroute", ref currentIndex, [.. options]))
      {
        if (currentIndex == 0)
        {
          if (rule != null)
            c.CategoryRetainerRules.Remove(rule);
        }
        else
        {
          var chosen = options[currentIndex];
          if (rule == null)
            c.CategoryRetainerRules.Add(new CategoryRetainerRule { CategoryId = categoryId, RetainerName = chosen });
          else
            rule.RetainerName = chosen;
        }
        c.Save();
      }
      if (retainerNames.Count == 0)
        Tip("在游戏内打开雇员列表，即可为下拉框载入雇员名称。");

      ImGui.PopID();
    }
  }

  /// <summary>Plain-language place for a reconcile key's container (the key itself is unchanged).</summary>
  private static string FriendlyPlace(InventoryType type, int slot)
  {
    var name = type.ToString();
    string place;
    if (name.StartsWith("Inventory", StringComparison.Ordinal) && int.TryParse(name["Inventory".Length..], out var bag))
      place = $"背包第 {bag} 页";
    else if (name.StartsWith("RetainerPage", StringComparison.Ordinal) && int.TryParse(name["RetainerPage".Length..], out var page))
      place = $"雇员背包第 {page} 页";
    else
      place = name;
    return $"{place}，第 {slot} 格";
  }

  /// <summary>
  /// 0.1.53.0: the reconcile-ledger quarantine, visible. A stack an earlier sweep moved OK that
  /// was still sitting in place afterwards stays put instead of re-moving every sweep; this list
  /// shows what is held, since when, and why, plus the retry policy. Read-only - entries leave on
  /// their own when the stack lands or moves on, and each held stack re-plans once 24 hours after
  /// its last move (a retry that still does not stick goes back in with a fresh stamp).
  /// 0.1.55.0: the list is far shorter in practice - a slot the mover refilled itself is released
  /// instead of held, which was the source of almost every entry this list used to show.
  /// 0.1.58.0: each row, and the list as a whole, can be released by hand. A hold whose cause was
  /// transient would otherwise sit out its full 24-hour window with the stack visibly not moving.
  /// Releasing drops the skip entry only - nothing is moved from here, and a stack the game
  /// refuses again is back in this list after the next sweep.
  /// </summary>
  private void DrawQuarantinedMoves()
  {
    var snapshot = ReconcileLedgerSource?.Invoke() ?? [];
    if (snapshot.Count == 0)
    {
      MarketChrome.CardHeader("被隔离的移动", "没有被隔离的移动。服务器静默拒绝的移动会出现在这里，而不是在每次批量处理时反复重试。");
      Tip(QuarantineTip);
      return;
    }

    MarketChrome.CardHeader("被隔离的移动", $"已暂扣 {snapshot.Count} 个堆叠。每个堆叠会在上次移动 24 小时后重试一次。");
    Tip(QuarantineTip);

    var now = DateTime.UtcNow;
    // 0.1.58.0: releasing is deferred to after the list is drawn - removing an entry mid-frame
    // would resize the rows being drawn.
    string? release = null;
    var releaseAll = false;
    if (ImGui.Button("立即全部重试##quarantinedRetryAll"))
      releaseAll = true;
    Tip("解除所有暂扣，让下一次自动上架批量处理重新规划这些堆叠。这里不会立即移动任何物品——若游戏再次拒绝移动，它会直接回到此列表。");
    MarketChrome.RowsDone();
    ImGui.Dummy(new Vector2(0, 4));

    foreach (var (key, recordedAt) in snapshot)
    {
      var age = now - recordedAt.ToUniversalTime();
      if (age < TimeSpan.Zero)
        age = TimeSpan.Zero;
      var ageText = age.TotalHours >= 1 ? $"{(int)age.TotalHours} 小时前" : $"{(int)age.TotalMinutes} 分钟前";
      var heldSince = $"暂扣自 {recordedAt.ToLocalTime():yyyy-MM-dd HH:mm}（{ageText}）";
      string title;
      string sub;
      if (!RoutingMove.TryParseReconcileKey(key, out var session, out var container, out var slot, out var itemId, out var hq))
      {
        title = key;
        sub = heldSince;
      }
      else
      {
        title = $"{ItemNameResolver.GetItemName(itemId)}{(hq ? " (HQ)" : "")}";
        sub = $"{session}, {FriendlyPlace((InventoryType)container, slot)} · {heldSince}";
      }
      if (MarketChrome.ActionRow(title, sub, $"立即重试##quarantinedRetry{key}", hq ? MarketChrome.HqMark : ""))
        release = key;
    }
    if (releaseAll)
      ReconcileLedgerReleaseAll?.Invoke();
    else if (release != null)
      ReconcileLedgerRelease?.Invoke(release);
  }

  private const string QuarantineTip = "之前的批量处理中显示移动成功、但随后仍留在原格的堆叠，说明服务器端并未真正生效，因此之后每次批量处理都会跳过它们，不再反复移动。如果自动上架自己又把该格填上了新物品，就不再视为被拒绝的移动，经同一格中转的堆叠也不会留在这里。所有被暂扣的堆叠都会在上次移动 24 小时后自动重试一次。";

  private static List<(uint Id, string Name, bool CanHq)> SearchItems(string query)
  {
    var sheet = Svc.Data.GetExcelSheet<Item>();
    var q = query.Trim();
    var exact = new List<(uint, string, bool)>();
    var prefix = new List<(uint, string, bool)>();
    var contains = new List<(uint, string, bool)>();
    foreach (var item in sheet)
    {
      if (item.RowId == 0 || item.ItemSearchCategory.RowId == 0 || item.IsUntradable) continue;
      var name = item.Name.ToString();
      if (name.Length == 0) continue;
      if (name.Equals(q, StringComparison.OrdinalIgnoreCase)) exact.Add((item.RowId, name, item.CanBeHq));
      else if (name.StartsWith(q, StringComparison.OrdinalIgnoreCase)) prefix.Add((item.RowId, name, item.CanBeHq));
      else if (name.Contains(q, StringComparison.OrdinalIgnoreCase)) contains.Add((item.RowId, name, item.CanBeHq));
      if (exact.Count + prefix.Count + contains.Count > 200) break;
    }
    return exact.Concat(prefix.OrderBy(x => x.Item2)).Concat(contains.OrderBy(x => x.Item2)).Take(25).ToList();
  }

  // =====================================================================================
  // Price matching tab (inherited)
  // =====================================================================================

  private static void DrawGeneralConfig()
  {
    var c = Plugin.Configuration;

    MarketChrome.Columns("pricematching",
      () =>
      {
        MarketChrome.Card("pricing_rules", () =>
        {
          MarketChrome.CardHeader("定价规则", $"当前模式：{UndercutModeText(c.UndercutMode)}。匹配与回退行为保持不变。");

          var hq = c.HQ;
          if (MarketChrome.Toggle("使用 HQ 价格", ref hq)) { c.HQ = hq; c.Save(); }
          Tip("勾选后，HQ 物品会参考 HQ 挂单的价格；如果市场布告板上没有 HQ 挂单，则本次定价失败。");

          var enumValues = Enum.GetNames<UndercutMode>();
          var index = Array.IndexOf(enumValues, c.UndercutMode.ToString());
          var modeLabels = enumValues.Select(name => name == nameof(UndercutMode.Percentage) ? "百分比" : "固定金额").ToArray();
          if (ComboField("定价模式", "##undercutModeCombo", ref index, modeLabels))
          {
            var value = Enum.Parse<UndercutMode>(enumValues[index]);
            if (value == UndercutMode.Percentage && c.UndercutAmount >= 100)
              c.UndercutAmount = 1;
            c.UndercutMode = value;
            c.Save();
          }
          Tip("选择按固定金币差额匹配，还是按百分比匹配（0 = 完全同价）。");

          int amount = c.UndercutAmount;
          bool amountChanged;
          if (c.UndercutMode == UndercutMode.FixedAmount)
            amountChanged = MarketChrome.Field("匹配差额（0 = 完全同价）", width => MarketChrome.IntInput("##undercutAmountFixed", ref amount, width), "金币");
          else
            amountChanged = MarketChrome.Field("匹配差额（0 = 完全同价）", width => MarketChrome.SliderInt("##undercutAmountPercentage", ref amount, 1, 99, width, " %"));
          if (amountChanged)
          {
            c.UndercutAmount = c.UndercutMode == UndercutMode.FixedAmount ? Math.Clamp(amount, 0, int.MaxValue) : amount;
            c.Save();
          }
          Tip("相对最低挂单下调的幅度。0 = 完全按最低价上架。");

          float maxUndercut = c.MaxUndercutPercentage;
          if (MarketChrome.Field("最大调价幅度", width => MarketChrome.SliderFloat("##maximumUndercutAmountPercentage", ref maxUndercut, 0.1f, 99.9f, width, "0.0", " %")))
          { c.MaxUndercutPercentage = MathF.Round(maxUndercut, 1); c.Save(); }
          Tip("已有挂单的单次降价幅度绝不会超过此值。自动上架刚创建的新挂单（占位价）不受此限制。");

          var undercutSelf = c.UndercutSelf;
          if (MarketChrome.Toggle("匹配自己的挂单", ref undercutSelf)) { c.UndercutSelf = undercutSelf; c.Save(); }
          Tip("勾选后，调价时也会参考自己雇员的挂单（默认会跳过）。");

          var useUniversalis = c.UseUniversalisDataCenterPrices;
          if (MarketChrome.Toggle("使用 Universalis 数据中心价格", ref useUniversalis)) { c.UseUniversalisDataCenterPrices = useUniversalis; c.Save(); }
          Tip("勾选后，查价时使用 Universalis 提供的整个数据中心最低挂单，而不是游戏内的“比价”窗口。");

          var saleHistory = c.UseUniversalisSaleHistoryFallback;
          if (MarketChrome.Toggle("布告板无挂单时按近期成交价定价", ref saleHistory)) { c.UseUniversalisSaleHistoryFallback = saleHistory; c.Save(); }
          Tip("当查价发现你的数据中心完全没有挂单时，按 Universalis 近期成交价的中位数上架，而不是把挂单留在占位价。\n这里用中位数而不是平均数：Universalis 自带的平均数容易被极端值拉高（曾有一件物品平均价为 1,824,207，中位数却只有 53,550）。");

          if (c.UseUniversalisSaleHistoryFallback)
          {
            int maxAge = c.SaleHistoryMaxAgeDays;
            MarketChrome.Indented(() =>
            {
              if (MarketChrome.Field("忽略早于以下天数的成交", width => MarketChrome.IntInput("##saleHistoryMaxAge", ref maxAge, width), "天"))
              {
                c.SaleHistoryMaxAgeDays = Math.Clamp(maxAge, SaleHistoryPricing.MinMaxAgeDays, SaleHistoryPricing.MaxMaxAgeDays);
                c.Save();
              }
              Tip("如果最新一笔成交也早于这个天数，就不会凭空估价：挂单保留占位价，并在聊天栏给出平常的提示。有些物品上一次成交已经是几年前了。");
            });
          }
        });

        MarketChrome.Card("timing", () =>
        {
          MarketChrome.CardHeader("计时", "给布告板响应预留的时间。");
          int mbDelay = c.GetMBPricesDelayMS;
          if (MarketChrome.Field("布告板查价延迟", width => MarketChrome.SliderInt("###sliderMBDelay", ref mbDelay, 1, 10000, width, " ms"))) { c.GetMBPricesDelayMS = mbDelay; c.Save(); }
          Tip("打开布告板价格列表前的等待时间。建议 3000–4000 ms。");

          int keepOpen = c.MarketBoardKeepOpenMS;
          if (MarketChrome.Field("布告板保持打开时间", width => MarketChrome.SliderInt("###sliderMBKeepOpen", ref keepOpen, 1, 10000, width, " ms"))) { c.MarketBoardKeepOpenMS = keepOpen; c.Save(); }
          Tip("读取价格时让布告板保持打开的时间。建议 1000–2000 ms。");
        });

        MarketChrome.Card("preflight", () =>
        {
          MarketChrome.CardHeader("自动调价预检", "自动调价会打开哪些挂单。");
          var preflight = c.AutoPinchPreflightEnabled;
          if (MarketChrome.Toggle("只重新定价 AllaganMarket 标记过的挂单", ref preflight)) { c.AutoPinchPreflightEnabled = preflight; c.Save(); }
          Tip("自动调价只打开雇员出售列表中 AllaganMarket 标记为被压价（红色）或过期（黄色）的挂单，以及仍停在 999,999,999 占位价的挂单。没有被 AllaganMarket 标记的物品绝不会被触碰——包括它从未检查过一次的物品。\n\n这需要安装 AllaganMarket 且其价格功能正常：本插件直接读取 AllaganMarket 保存的价格数据（两者之间没有 IPC），因此如果未安装 AllaganMarket 或它没有任何缓存，除了占位价挂单外都不会被重新定价。取消勾选即可恢复旧版逐个遍历全部挂单的行为。");
        }, fill: true);
      },
      () =>
      {
        MarketChrome.Card("messages", () =>
        {
          MarketChrome.CardHeader("消息与显示", "聊天栏、右键菜单、缓存与诊断设置。");

          bool chatErrors = c.ShowErrorsInChat;
          if (MarketChrome.Toggle("在聊天栏显示错误", ref chatErrors)) { c.ShowErrorsInChat = chatErrors; c.Save(); }

          bool adjustments = c.ShowPriceAdjustmentsMessages;
          if (MarketChrome.Toggle("显示调价消息", ref adjustments)) { c.ShowPriceAdjustmentsMessages = adjustments; c.Save(); }

          bool retainerNames = c.ShowRetainerNames;
          if (MarketChrome.Toggle("显示雇员名称", ref retainerNames)) { c.ShowRetainerNames = retainerNames; c.Save(); }

          var showCtx = c.ShowInventoryContextMenuEntry;
          if (MarketChrome.Toggle("显示库存右键菜单项", ref showCtx)) { c.ShowInventoryContextMenuEntry = showCtx; c.Save(); }
          Tip("在库存物品的右键菜单中添加“添加到自动上架”和“添加价格限制”。");

          int defaultAmount = c.DefaultAmount;
          if (MarketChrome.Field("默认金额", width => MarketChrome.IntInput("##defaultAmount", ref defaultAmount, width), "金币"))
          { c.DefaultAmount = Math.Clamp(defaultAmount, 0, int.MaxValue); c.Save(); }
          Tip("找不到布告板价格时使用的价格（0 = 保持挂单不动）。");

          MarketChrome.RowsDone();
          ImGui.Dummy(new Vector2(0, 8));
          if (ImGui.Button("清除雇员缓存")) { c.SeenRetainers.Clear(); c.Save(); }
          Tip("清除已记录的自有雇员列表（用于避免压自己的价）。");

          if (c.ImportedFromDagobert)
          {
            ImGui.Dummy(new Vector2(0, 8));
            MarketChrome.Notice("已导入 · 设置已从 Dagobert Price Matcher 导入。你可以卸载那个插件了。", UiState.Idle);
          }
        });

        MarketChrome.Card("diagnostics", () =>
        {
          MarketChrome.CardHeader("高级 / 诊断", "仅写入本地的定价决策日志；不改变定价行为。");
          var telemetry = c.DecisionTelemetry;
          if (MarketChrome.Toggle("记录定价决策", ref telemetry)) { c.DecisionTelemetry = telemetry; c.Save(); }
          Tip("默认关闭。开启后，Lazy Market Companion 每做出一次定价决策，都会向 Dalamud\n" +
              "插件日志写入一行诊断信息——既包括最终采用的价格，也包括因超过最大降幅\n" +
              "而被拒绝的价格。每行包含物品、数量、旧价、新价、价格来源和变动百分比，\n" +
              "并以 \"" + MarketTelemetry.Prefix + "\" 开头。\n\n" +
              "它不会改变任何定价行为，也不会向任何地方发送数据——这些行只写入你自己的本地插件日志，\n" +
              "方便事后检查按布告板匹配是否真的比回退价赚得更多。\n\n" +
              "等同于 /lmc telemetry on|off。");
          MarketChrome.RowsDone();
          ImGui.Dummy(new Vector2(0, 4));
          MarketChrome.Secondary($"将 \"{MarketTelemetry.Prefix}\" 开头的行写入插件日志，数据不会离开本机。");
        }, fill: true);
      });
  }

  // =====================================================================================
  // Min/Max tab (inherited)
  // =====================================================================================

  private static void DrawItemPriceLimits()
  {
    MarketChrome.Card("price_limits", () =>
    {
      MarketChrome.CardHeader("已保存的价格限制", "每个物品的最低与最高单价。0 = 不限制。", $"{Plugin.Configuration.ItemPriceLimits.Count} 条限制");

      if (Plugin.Configuration.ItemPriceLimits.Count == 0)
      {
        MarketChrome.Notice("空 · 请在背包中右键物品并选择“添加价格限制”。", UiState.Empty);
        return;
      }

      ItemPriceLimit? limitToRemove = null;
      if (MarketChrome.BeginTable("##itemPriceLimitsTable", 4, ImGuiTableFlags.None, new Vector2(MarketChrome.Avail(), 0)))
      {
        ImGui.TableSetupColumn("物品", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("最低价", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("最高价", ImGuiTableColumnFlags.WidthFixed, 150f);
        ImGui.TableSetupColumn("移除", ImGuiTableColumnFlags.WidthFixed, 96f);
        MarketChrome.TableHeader(("物品", false), ("最低价", false), ("最高价", false), ("", false));

        foreach (var limit in Plugin.Configuration.ItemPriceLimits
              .OrderBy(limit => ItemNameResolver.GetItemName(limit.ItemId))
              .ThenBy(limit => limit.ItemId)
              .ToList())
        {
          ImGui.TableNextRow();
          ImGui.TableNextColumn();
          ImGui.AlignTextToFramePadding();
          MarketChrome.CellText(ItemNameResolver.GetItemName(limit.ItemId));
          if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"物品 ID：{limit.ItemId}");

          ImGui.TableNextColumn();
          var minPrice = limit.MinPrice;
          ImGui.SetNextItemWidth(-1);
          if (ImGui.InputInt($"##itemPriceLimitMin{limit.ItemId}", ref minPrice))
          {
            limit.MinPrice = Math.Clamp(minPrice, 0, int.MaxValue);
            if (limit.MaxPrice > 0 && limit.MaxPrice < limit.MinPrice)
              limit.MaxPrice = limit.MinPrice;
            Plugin.Configuration.Save();
          }

          ImGui.TableNextColumn();
          var maxPrice = limit.MaxPrice;
          ImGui.SetNextItemWidth(-1);
          if (ImGui.InputInt($"##itemPriceLimitMax{limit.ItemId}", ref maxPrice))
          {
            limit.MaxPrice = Math.Clamp(maxPrice, 0, int.MaxValue);
            if (limit.MaxPrice > 0 && limit.MinPrice > limit.MaxPrice)
              limit.MinPrice = limit.MaxPrice;
            Plugin.Configuration.Save();
          }

          ImGui.TableNextColumn();
          if (ImGui.Button($"移除##itemPriceLimitRemove{limit.ItemId}"))
            limitToRemove = limit;
        }

        ImGui.EndTable();
      }

      if (limitToRemove != null)
      {
        Plugin.Configuration.ItemPriceLimits.Remove(limitToRemove);
        Plugin.Configuration.Save();
      }
    });
  }

  // =====================================================================================
  // Retainers + hotkeys tab (inherited)
  // =====================================================================================

  private static void DrawRetainersAndHotkeys()
  {
    var c = Plugin.Configuration;

    MarketChrome.Card("retainers", () =>
    {
      unsafe
      {
        string[]? retainerNameArray = null;
        bool namesUpdated = false;

        if (TryGetAddonByName<AtkUnitBase>("RetainerList", out var addon) && IsAddonReady(addon))
        {
          try
          {
            var retainerList = new AddonMaster.RetainerList(addon);
            retainerNameArray = [.. retainerList.Retainers.Select(r => r.Name)];
            var currentNames = new HashSet<string>(retainerNameArray);
            var storedNames = new HashSet<string>(c.LastKnownRetainerNames);
            if (!currentNames.SetEquals(storedNames))
            {
              c.LastKnownRetainerNames = [.. retainerNameArray];
              c.EnabledRetainerNames.RemoveWhere(name => !currentNames.Contains(name) && name != Configuration.ALL_DISABLED_SENTINEL);
              c.Save();
              namesUpdated = true;
            }
          }
          catch { }
        }

        var namesToDisplay = retainerNameArray ?? [.. c.LastKnownRetainerNames];
        var cached = namesToDisplay.Length > 0 && retainerNameArray == null && !namesUpdated;
        MarketChrome.CardHeader("雇员选择", cached
          ? "未勾选的雇员会被批量处理与 AutoRetainer 跳过。当前显示的是缓存列表；请在游戏内打开雇员列表以刷新。"
          : "未勾选的雇员会被批量处理与 AutoRetainer 跳过。打开雇员列表可刷新名称。");
        Tip("未勾选的雇员会被批量处理按钮跳过，也绝不会从 AutoRetainer 那里接管。\r\n请在游戏内打开雇员列表以刷新名称。");

        if (namesToDisplay.Length > 0)
        {
          var columns = MarketChrome.Avail() >= 560 ? 2 : 1;
          MarketChrome.Grid(namesToDisplay.Length, columns, i =>
          {
            string retainerName = namesToDisplay[i];
            bool allDisabled = c.EnabledRetainerNames.Contains(Configuration.ALL_DISABLED_SENTINEL);
            bool enabled = !allDisabled && (c.EnabledRetainerNames.Count == 0 || c.EnabledRetainerNames.Contains(retainerName));

            if (MarketChrome.Toggle($"{retainerName}##retainer{i}", ref enabled))
            {
              c.EnabledRetainerNames.Remove(Configuration.ALL_DISABLED_SENTINEL);
              if (enabled)
              {
                c.EnabledRetainerNames.Add(retainerName);
                if (c.EnabledRetainerNames.Count == namesToDisplay.Length)
                  c.EnabledRetainerNames.Clear();
              }
              else
              {
                if (c.EnabledRetainerNames.Count == 0)
                {
                  foreach (string name in namesToDisplay)
                    if (name != retainerName)
                      c.EnabledRetainerNames.Add(name);
                }
                else
                {
                  c.EnabledRetainerNames.Remove(retainerName);
                  if (c.EnabledRetainerNames.Count == 0)
                    c.EnabledRetainerNames.Add(Configuration.ALL_DISABLED_SENTINEL);
                }
              }
              c.Save();
            }
          });
        }
        else
        {
          MarketChrome.Notice("受阻 · 请在游戏内打开雇员列表以配置雇员选择。", UiState.Blocked);
        }
      }
    });

    MarketChrome.Card("hotkeys", () =>
    {
      MarketChrome.CardHeader("快捷键", "用于上架与调价的键盘操作。");
      bool enablePostPinchKey = c.EnablePostPinchkey;
      var postKey = Array.IndexOf(_virtualKeyStrings, c.PostPinchKey.ToString());
      if (MarketChrome.ToggleWith("启用上架后调价快捷键", ref enablePostPinchKey, enablePostPinchKey ? 150 : 0,
            enablePostPinchKey ? width => MarketChrome.Combo("##postPinchKeyCombo", ref postKey, _virtualKeyStrings, width) : null))
      {
        c.EnablePostPinchkey = enablePostPinchKey;
        c.Save();
      }
      Tip("手动上架物品时按住此键，可自动填入匹配后的价格。");
      if (enablePostPinchKey && postKey >= 0 && _virtualKeyStrings[postKey] != c.PostPinchKey.ToString())
      { c.PostPinchKey = Enum.Parse<VirtualKey>(_virtualKeyStrings[postKey]); c.Save(); }

      bool enablePinchKey = c.EnablePinchKey;
      var pinchKey = Array.IndexOf(_virtualKeyStrings, c.PinchKey.ToString());
      if (MarketChrome.ToggleWith("启用调价快捷键", ref enablePinchKey, enablePinchKey ? 150 : 0,
            enablePinchKey ? width => MarketChrome.Combo("##pinchKeyCombo", ref pinchKey, _virtualKeyStrings, width) : null))
      {
        c.EnablePinchKey = enablePinchKey;
        c.Save();
      }
      Tip("打开雇员列表或出售列表时按此键，开始批量处理。");
      if (enablePinchKey && pinchKey >= 0 && _virtualKeyStrings[pinchKey] != c.PinchKey.ToString())
      { c.PinchKey = Enum.Parse<VirtualKey>(_virtualKeyStrings[pinchKey]); c.Save(); }
    });

    // Issue #12: the overlay buttons sit top-right on the retainer windows and can cover the
    // venture currency and the close button, so each one can be hidden here.
    MarketChrome.Card("overlay_buttons", () =>
    {
      MarketChrome.CardHeader("雇员窗口按钮", "隐藏会遮挡游戏界面的悬停按钮。隐藏后仍可通过现有命令执行对应操作。");

      var showPinch = c.ShowAutoPinchOverlayButton;
      if (MarketChrome.Toggle("显示“自动调价”", ref showPinch)) { c.ShowAutoPinchOverlayButton = showPinch; c.Save(); }

      var showAutoMarket = c.ShowAutoMarketOverlayButton;
      if (MarketChrome.Toggle("显示“自动上架”", ref showAutoMarket)) { c.ShowAutoMarketOverlayButton = showAutoMarket; c.Save(); }

      var showSweep = c.ShowSweepToBagsOverlayButton;
      if (MarketChrome.Toggle("显示“回收到背包”", ref showSweep)) { c.ShowSweepToBagsOverlayButton = showSweep; c.Save(); }
    });

    MarketChrome.Card("support", () =>
    {
      MarketChrome.CardHeader("问题报告", "生成一份与现有报告命令相同的本地问题报告。");
      Plugin.Telemetry?.DrawReportButton("报告问题");
    });
  }

  private static void Tip(string text)
  {
    if (ImGui.IsItemHovered())
      ImGui.SetTooltip(text);
  }

  private static void TipAlways(string text)
  {
    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
      ImGui.SetTooltip(text);
  }
}
