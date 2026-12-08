# cbot-live-xauusd-flowrsi-h1 — tham số chạy bot

| Mục | Giá trị |
|---|---|
| Container | `cbot-live-xauusd-flowrsi-h1` |
| Account | `6094347` (live) |
| Symbol / Period | `XAUUSD` / `h1` |
| BotId | `FlowRSI-XAUUSD-H1` |
| Algo | `FlowRsiBot.algo` |
| Image | `ghcr.io/spotware/ctrader-console:latest` |
| Container start | `2026-12-03 10:49:42Z` |
| Nguồn | `docker inspect` (Config.Cmd) + bảng `Running cBot with parameters` cuối cùng trong container log |
| DB cbot_configs | id=38 |

Command chạy đầy đủ: [`cbot-live-xauusd-flowrsi-h1-run.sh`](cbot-live-xauusd-flowrsi-h1-run.sh).

## Tham số hiệu lực

| # | Tham số | Giá trị | Nguồn | Mặc định | Nhóm |
|---:|---|---|---|---|---|
| 1 | `Symbol` | `XAUUSD` | cmd arg | `` | Runtime |
| 2 | `Period` | `h1` | cmd arg | `` | Runtime |
| 3 | `BotId` | `FlowRSI-XAUUSD-H1` | cmd arg | `"FlowRSI"` | General |
| 4 | `AccountLabel` | `live` | cmd arg | `"FlowRSI-Standard"` | General |
| 5 | `ShowLogs` | `True` | default value | `true` | General |
| 6 | `FastRsiPeriod` | `7` | cmd arg | `7` | Nested RSI Engine |
| 7 | `SlowRsiPeriod` | `14` | cmd arg | `14` | Nested RSI Engine |
| 8 | `RsiCrossLookbackBars` | `3` | default value | `3` | Nested RSI Engine |
| 9 | `RsiBullishCrossMin` | `25` | default value | `25.0` | Nested RSI Engine |
| 10 | `RsiBullishCrossMax` | `50` | default value | `50.0` | Nested RSI Engine |
| 11 | `RsiBearishCrossMin` | `50` | default value | `50.0` | Nested RSI Engine |
| 12 | `RsiBearishCrossMax` | `75` | default value | `75.0` | Nested RSI Engine |
| 13 | `EnableSmcFilter` | `true` | cmd arg | `true` | SMC & ICT Market Structure |
| 14 | `SwingLookback` | `5` | default value | `5` | SMC & ICT Market Structure |
| 15 | `EnableFvgDetection` | `true` | cmd arg | `true` | SMC & ICT Market Structure |
| 16 | `FvgMinPips` | `300.0` | cmd arg | `2.0` | SMC & ICT Market Structure |
| 17 | `EnablePremiumDiscountFilter` | `True` | default value | `true` | SMC & ICT Market Structure |
| 18 | `EquilibriumThreshold` | `0.5` | default value | `0.5` | SMC & ICT Market Structure |
| 19 | `EnableLiquiditySweepFilter` | `True` | default value | `true` | SMC & ICT Market Structure |
| 20 | `EnableMacroTmsFilter` | `true` | cmd arg | `true` | Macro TMS Trend Filter |
| 21 | `MacroTimeFrame` | `Hour4` | cmd arg | `"Hour"` | Macro TMS Trend Filter |
| 22 | `MinTdiFlipSeparation` | `1` | default value | `1.0` | Macro TMS Trend Filter |
| 23 | `MinBarsBetweenFlips` | `2` | default value | `2` | Macro TMS Trend Filter |
| 24 | `MaxMacroLockAgeBars` | `8` | cmd arg | `24` | Macro TMS Trend Filter |
| 25 | `MacroEmaPeriod` | `50` | default value | `50` | Macro TMS Trend Filter |
| 26 | `MacroRsiPeriod` | `6` | default value | `6` | Macro TMS Trend Filter |
| 27 | `MacroRedPeriod` | `6` | default value | `6` | Macro TMS Trend Filter |
| 28 | `MacroStochKPeriod` | `6` | default value | `6` | Macro TMS Trend Filter |
| 29 | `MacroStochDPeriod` | `6` | default value | `6` | Macro TMS Trend Filter |
| 30 | `MacroStochSlowing` | `4` | default value | `4` | Macro TMS Trend Filter |
| 31 | `RiskPercentage` | `3.0` | cmd arg | `0.5` | Risk Management |
| 32 | `MaxRiskPerTradeMoney` | `100.0` | cmd arg | `50.0` | Risk Management |
| 33 | `MaxMinLotRiskMultiple` | `2.5` | cmd arg | `1.5` | Risk Management |
| 34 | `FixedLots` | `0.02` | cmd arg | `0.0` | Risk Management |
| 35 | `MaxAllowedLots` | `0.02` | cmd arg | `0.0` | Risk Management |
| 36 | `SlMode` | `0` | default value | `StopLossType.Technical_Swing` | Risk Management |
| 37 | `TpMode` | `1` | default value | `TakeProfitType.Risk_Reward_Ratio` | Risk Management |
| 38 | `AtrPeriod` | `14` | default value | `14` | Risk Management |
| 39 | `AtrSlMultiplier` | `1.5` | default value | `1.5` | Risk Management |
| 40 | `AtrTpMultiplier` | `3` | default value | `3.0` | Risk Management |
| 41 | `TargetRiskReward` | `1.5` | cmd arg | `1.5` | Risk Management |
| 42 | `MinSlFloorPips` | `2800.0` | cmd arg | `15.0` | Risk Management |
| 43 | `FixedSlPips` | `30` | default value | `30.0` | Risk Management |
| 44 | `FixedTpPips` | `60` | default value | `60.0` | Risk Management |
| 45 | `MaxSpreadPips` | `60.0` | cmd arg | `30.0` | Risk Management |
| 46 | `MaxPositionsAllowed` | `1` | default value | `1` | Risk Management |
| 47 | `EnableHighWatermarkCut` | `False` | default value | `false` | Risk Management |
| 48 | `HighWatermarkCutThreshold` | `5` | default value | `5.0` | Risk Management |
| 49 | `EnableBreakEven` | `false` | cmd arg | `false` | Position Protection |
| 50 | `BeMode` | `0` | default value | `BreakEvenTriggerMode.Risk_Reward_Ratio` | Position Protection |
| 51 | `BreakEvenTriggerRr` | `1.0` | cmd arg | `1.0` | Position Protection |
| 52 | `BreakEvenTriggerPips` | `20` | default value | `20.0` | Position Protection |
| 53 | `MinBreakEvenPips` | `2000.0` | cmd arg | `10.0` | Position Protection |
| 54 | `BreakEvenExtraPips` | `120.0` | cmd arg | `0.5` | Position Protection |
| 55 | `EnableTrailingStop` | `true` | cmd arg | `true` | Position Protection |
| 56 | `TrailingStopTriggerRr` | `1.2` | cmd arg | `1.2` | Position Protection |
| 57 | `TrailingStopDistancePips` | `1600.0` | cmd arg | `25.0` | Position Protection |
| 58 | `EnablePartialClose` | `True` | default value | `true` | Position Protection |
| 59 | `PartialCloseRatio` | `0.5` | default value | `0.5` | Position Protection |
| 60 | `RemoveTpOnTrailing` | `True` | default value | `true` | Position Protection |
| 61 | `UseAiGateMode` | `true` | cmd arg | `true` | AI Agent Integration |
| 62 | `AllowTechnicalFallbackOnAiFailure` | `False` | default value | `false` | AI Agent Integration |
| 63 | `ApiUrl` | `http://127.0.0.1:8000/trade` | cmd arg | `"http://127.0.0.1:8000/trade"` | AI Agent Integration |
| 64 | `AiTelemetryUrl` | `http://127.0.0.1:8000/api/tick` | default value | `"http://127.0.0.1:8000/api/tick"` | AI Agent Integration |
| 65 | `AiReportUrl` | `http://127.0.0.1:8000/portfolio/report` | default value | `"http://127.0.0.1:8000/portfolio/report"` | AI Agent Integration |
| 66 | `CommandPollMs` | `2000` | default value | `2000` | AI Agent Integration |
| 67 | `AiConfidenceThreshold` | `75` | default value | `75.0` | AI Agent Integration |
| 68 | `EnableNewsFilter` | `True` | default value | `true` | News Filter |
| 69 | `MinsBeforeNews` | `30` | default value | `30` | News Filter |
| 70 | `MinsAfterNews` | `30` | default value | `30` | News Filter |
| 71 | `FilterHighImpact` | `True` | default value | `true` | News Filter |
| 72 | `FilterMediumImpact` | `False` | default value | `false` | News Filter |
| 73 | `TargetNewsCurrencies` | `` | default value | `""` | News Filter |
| 74 | `EnableTelegramAlerts` | `False` | default value | `false` | Telegram Integration |
| 75 | `TelegramBotToken` | `` | default value | `""` | Telegram Integration |
| 76 | `TelegramChatId` | `` | default value | `""` | Telegram Integration |
| 77 | `SendChartScreenshot` | `False` | default value | `false` | Telegram Integration |
| 78 | `SendAiAdjustAlerts` | `True` | default value | `true` | Telegram Integration |

Tổng: 78 tham số.
