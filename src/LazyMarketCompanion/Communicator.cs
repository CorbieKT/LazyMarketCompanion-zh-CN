using System;
using System.Linq;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace LazyMarketCompanion;

public static class Communicator
{
  private const string Prefix = "[LMC] ";
  private static readonly ExcelSheet<Item> ItemSheet = Svc.Data.GetExcelSheet<Item>();

  public static void PrintInfo(string message)
  {
    Svc.Chat.Print(Prefix + message);
  }

  public static void PrintPriceUpdate(string itemName, int? oldPrice, int? newPrice, float cutPercentage, bool priceFromUniversalis = false)
  {
    if (!Plugin.Configuration.ShowPriceAdjustmentsMessages)
      return;

    if (oldPrice == null || newPrice == null || oldPrice.Value == newPrice.Value)
      return;

    var dec = oldPrice.Value > newPrice.Value ? "下调" : "上调";
    var sourceText = priceFromUniversalis ? "（来自 Universalis 数据中心）" : string.Empty;
    var itemPayload = RawItemNameToItemPayload(itemName);

    if (itemPayload != null)
    {
      Svc.Chat.Print(new SeStringBuilder()
          .AddText(Prefix)
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText($": 匹配调价 {oldPrice.Value:N0} → {newPrice.Value:N0} 金币{sourceText}，{dec} {MathF.Abs(MathF.Round(cutPercentage, 2))}%")
          .Build());
    }
    else
      Svc.Chat.Print($"{Prefix}{itemName}: 匹配调价 {oldPrice.Value:N0} → {newPrice.Value:N0} 金币{sourceText}，{dec} {MathF.Abs(MathF.Round(cutPercentage, 2))}%");
  }

  public static void PrintNewListingPriced(string itemName, int price, bool priceFromUniversalis)
  {
    if (!Plugin.Configuration.ShowAutoMarketMessages)
      return;

    var sourceText = priceFromUniversalis ? " (Universalis)" : string.Empty;
    var itemPayload = RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
    {
      Svc.Chat.Print(new SeStringBuilder()
          .AddText(Prefix)
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText($": 新挂单定价 {price:N0} 金币{sourceText}")
          .Build());
    }
    else
      Svc.Chat.Print($"{Prefix}{itemName}: 新挂单定价 {price:N0} 金币{sourceText}");
  }

  public static void PrintListed(uint itemId, bool hq, int quantity)
  {
    if (!Plugin.Configuration.ShowAutoMarketMessages)
      return;

    Svc.Chat.Print(new SeStringBuilder()
        .AddText(Prefix + "已上架 ")
        .AddItemLink(itemId, hq)
        .AddText($" ×{quantity}")
        .Build());
  }

  public static void PrintSweepDone(int listed, int failures, int vendored = 0, int heldBack = 0, int vendorFailures = 0, int pulled = 0, int unconfirmed = 0, int routed = 0, int runId = 0)
  {
    var didAnything = listed != 0 || failures != 0 || vendored != 0 || heldBack != 0 || vendorFailures != 0 || pulled != 0 || unconfirmed != 0 || routed != 0;

    // 0.1.27.0: the closing line is now written to the plugin log as well - it was chat-only, and
    // chat lines never reach the harvested plugin logs, so a run's vendored count could not be
    // verified from them after the fact. Logged whenever the run did anything; a no-op run stays
    // silent in both channels.
    // 0.2.6.0: the logged line carries the run id (DoneLine.RunDoneLogLine, case 156) so the
    // counters reconcile against THAT run's op lines - a session can contain several runs.
    if (didAnything)
      Svc.Log.Information(runId > 0
        ? "[LMC] " + AutoMarket.DoneLine.RunDoneLogLine(runId, FormatDoneLine(listed, failures, vendored, heldBack, vendorFailures, pulled, unconfirmed, routed))
        : "[LMC] Auto-Market run " + FormatDoneLine(listed, failures, vendored, heldBack, vendorFailures, pulled, unconfirmed, routed));

    if (!Plugin.Configuration.ShowAutoMarketMessages && !didAnything)
      return;

    Svc.Chat.Print(Prefix + FormatDoneLine(listed, failures, vendored, heldBack, vendorFailures, pulled, unconfirmed, routed));
  }

  /// <summary>
  /// The Auto-Market run's closing chat line. The format lives in AutoMarket/DoneLine.cs
  /// (Dalamud-free) so the offline harness can pin it (case 40). 0.1.15.0 adds the vendoring-failure
  /// clause: the 0.1.12.0 build announced the vendoring plan and then reported nothing when every op
  /// failed, so a 0/7 run read as success.
  /// </summary>
  public static string FormatDoneLine(int listed, int failures, int vendored, int heldBack, int vendorFailures, int pulled = 0, int unconfirmed = 0, int routed = 0)
    => AutoMarket.DoneLine.Format(listed, failures, vendored, heldBack, vendorFailures, pulled, unconfirmed, routed: routed);

  private static ItemPayload? RawItemNameToItemPayload(string itemName)
  {
    var seString = SeString.Parse(Encoding.UTF8.GetBytes(itemName));
    var textPayloads = seString.Payloads.OfType<TextPayload>().ToList();
    if (textPayloads.Count == 0)
      return null;

    var cleanedName = "";
    var isHq = false;

    if (textPayloads.Count == 1)
    {
      cleanedName = textPayloads[0].Text?.Trim() ?? string.Empty;
    }
    else
    {
      var nameParts = new StringBuilder();
      for (int i = 1; i < textPayloads.Count; i++)
      {
        var text = textPayloads[i].Text;
        if (i == 1 && text?.Length >= 2 && text[1] == '\u0003')
          text = text[2..];
        nameParts.Append(text);
      }

      cleanedName = nameParts.ToString();
      if (cleanedName.Length >= 1 && cleanedName[^1] == '\uE03C')
      {
        isHq = true;
        cleanedName = cleanedName[..^1].TrimEnd();
      }
      else
        cleanedName = cleanedName.TrimEnd();
    }

    var item = ItemSheet.FirstOrDefault(i => i.Name.ToString().Equals(cleanedName, StringComparison.OrdinalIgnoreCase));
    return item.RowId > 0 ? new ItemPayload(item.RowId, isHq) : null;
  }

  public static void PrintAboveMaxCutError(string itemName)
  {
    if (!Plugin.Configuration.ShowErrorsInChat)
      return;

    var itemPayload = RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
    {
      Svc.Chat.PrintError(new SeStringBuilder()
          .AddText(Prefix)
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText($": 已忽略，因为降价幅度会超过 {Plugin.Configuration.MaxUndercutPercentage}%")
          .Build());
    }
    else
      Svc.Chat.PrintError($"{Prefix}{itemName}: 已忽略，因为降价幅度会超过 {Plugin.Configuration.MaxUndercutPercentage}%");
  }

  public static void PrintRetainerName(string name)
  {
    if (!Plugin.Configuration.ShowRetainerNames)
      return;

    Svc.Chat.Print(new SeStringBuilder()
        .AddText(Prefix + "雇员 ")
        .AddUiForeground(name, 561)
        .Build());
  }

  public static void PrintNoPriceToSetError(string itemName, bool placeholderListing = false, string? universalisFailureReason = null)
  {
    if (!Plugin.Configuration.ShowErrorsInChat)
      return;

    // Universalis normally prices an empty board from its recent sales (0.1.8.0), so reaching this
    // message means the fallback itself could not answer - say why, so "set it manually" only ever
    // means Universalis had nothing usable, not that the plugin declined to look.
    var suffix = placeholderListing
      ? ": 未找到布告板价格——新挂单仍停在占位价，请手动改价"
      : ": 没有可设置的价格，请手动定价";
    if (!string.IsNullOrEmpty(universalisFailureReason))
      suffix += $" ({universalisFailureReason})";
    var itemPayload = RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
    {
      Svc.Chat.PrintError(new SeStringBuilder()
          .AddText(Prefix)
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText(suffix)
          .Build());
    }
    else
      Svc.Chat.PrintError($"{Prefix}{itemName}{suffix}");
  }

  public static void PrintUsingDefaultAmountWarning(string itemName, int amount)
  {
    if (!Plugin.Configuration.ShowErrorsInChat)
      return;

    var itemPayload = RawItemNameToItemPayload(itemName);
    if (itemPayload != null)
    {
      Svc.Chat.PrintError(new SeStringBuilder()
          .AddText(Prefix)
          .AddItemLink(itemPayload.ItemId, itemPayload.IsHQ)
          .AddText($": 使用默认金额 {amount}")
          .Build());
    }
    else
      Svc.Chat.PrintError($"{Prefix}{itemName}: 使用默认金额 {amount}");
  }

  public static void PrintAllRetainersDisabled()
  {
    Svc.Chat.PrintError(new SeStringBuilder()
        .AddText(Prefix + "所有雇员均已禁用。打开配置：")
        .Add(Plugin.ConfigLinkPayload)
        .AddUiForeground("/lmc", 31)
        .Build());
  }
}
