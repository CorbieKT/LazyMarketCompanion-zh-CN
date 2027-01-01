using System;
using System.Collections.Generic;

namespace LazyMarketCompanion.AutoMarket;

// Dalamud-free; exercised by tests/LazyMarketCompanion.Harness (case 169).
//
// 0.2.8.31: the interrupted-sweep chat text in one place. When the run stops while a yes/no
// window is still open on screen - the buyback confirm a failed run leaves to the player -
// the message says so, and the no-sweep variant stops claiming "its dialogs were closed",
// which would be false. The caller decides whether a window is open; this class never
// touches the game.

/// <summary>Builds the interrupted-sweep message (see MarketAutomation.ReportInterruptedSweep).</summary>
public static class InterruptedSweepMessage
{
  /// <summary>Appended when a yes/no window is still open on screen.</summary>
  public const string YesNoOpenSentence =
    " 屏幕上仍有一个“是/否”确认窗口：请回答它，才能返回雇员列表。";

  /// <summary>
  /// The message for the stage and reason a run stopped at. <paramref name="sweepActive"/> false
  /// means no sweep was in flight; otherwise <paramref name="notRun"/> names the planned
  /// retainers that did not run (empty: every planned retainer had finished). A yes/no window
  /// still open (<paramref name="yesnoOpen"/>) appends <see cref="YesNoOpenSentence"/>, and the
  /// no-sweep variant drops "its dialogs were closed", which would be false.
  /// </summary>
  public static string Build(
    string stage, string reason, bool sweepActive, IReadOnlyList<string> notRun, bool yesnoOpen)
  {
    string text;
    if (!sweepActive)
      text = yesnoOpen
        ? $"自动上架已在步骤 {stage} 停止（{reason}）。"
        : $"自动上架已在步骤 {stage} 停止（{reason}）；相关对话框已关闭。";
    else if (notRun.Count == 0)
      text = $"自动上架已在步骤 {stage} 停止（{reason}）；所有计划内的雇员均已完成。";
    else
      text = $"自动上架已在步骤 {stage} 停止（{reason}）。未运行：{string.Join("、", notRun)}。请在 30 分钟内重新开始批量处理，届时只会运行这些雇员。";
    if (yesnoOpen)
      text += YesNoOpenSentence;
    return text;
  }
}
