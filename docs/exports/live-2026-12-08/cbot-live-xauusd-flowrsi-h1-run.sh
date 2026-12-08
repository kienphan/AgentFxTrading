#!/usr/bin/env bash
# cbot-live-xauusd-flowrsi-h1 - exact live run command (exported from running container 2026-12-03 10:49:42Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | XAUUSD h1 | BotId FlowRSI-XAUUSD-H1
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-xauusd-flowrsi-h1
set -euo pipefail

docker run -d \
  --name cbot-live-xauusd-flowrsi-h1 \
  --restart unless-stopped \
  --network host \
  --memory=256m \
  -v /root/AgentFxTrading:/workspace \
  -v /root:/root \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/FlowRsiBot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --symbol=XAUUSD \
  --period=h1 \
  --full-access \
  --BotId=FlowRSI-XAUUSD-H1 \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --FastRsiPeriod=7 \
  --SlowRsiPeriod=14 \
  --EnableSmcFilter=true \
  --EnableFvgDetection=true \
  --FvgMinPips=300.0 \
  --MaxSpreadPips=60.0 \
  --FixedLots=0.02 \
  --MaxAllowedLots=0.02 \
  --RiskPercentage=3.0 \
  --MinSlFloorPips=2800.0 \
  --MaxRiskPerTradeMoney=100.0 \
  --TargetRiskReward=1.5 \
  --UseAiGateMode=true \
  --EnableBreakEven=false \
  --BreakEvenTriggerRr=1.0 \
  --MinBreakEvenPips=2000.0 \
  --BreakEvenExtraPips=120.0 \
  --EnableTrailingStop=true \
  --TrailingStopTriggerRr=1.2 \
  --TrailingStopDistancePips=1600.0 \
  --EnableMacroTmsFilter=true \
  --MacroTimeFrame=Hour4 \
  --MaxMacroLockAgeBars=8 \
  --MaxMinLotRiskMultiple=2.5
