#!/usr/bin/env bash
# cbot-live-gbpaud-orb-re2 - exact live run command (exported from running container 2026-12-05 03:16:57Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | GBPAUD m15 | BotId orb_gbpaud_re2
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-gbpaud-orb-re2
set -euo pipefail

docker run -d \
  --name cbot-live-gbpaud-orb-re2 \
  --restart unless-stopped \
  --network host \
  -v /root/AgentFxTrading:/workspace \
  -v /root:/root \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrbRE2Bot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --period=m15 \
  --full-access \
  --symbol=GBPAUD \
  --BotId=orb_gbpaud_re2 \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --OpeningRangeMinutes=15 \
  --TickBufferPips=0.5 \
  --MaType=Ema \
  --MaFastLength=10 \
  --MaSlowLength=20 \
  --WhipsawGuardEnabled=true \
  --WhipsawWindowMinutes=0 \
  --MaxEntryWindowMinutes=180 \
  --TrendFilterMode=MaCross \
  --SessionOpenHourWinterUtc=8 \
  --SessionOpenMinute=0 \
  --SessionDstRule=Europe \
  --EodFlattenHourWinterUtc=16 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=8.0 \
  --DailyAtrMultiplier=1.0 \
  --MinSlPips=20.0 \
  --TakeProfitRMultiple=1.5 \
  --FixedLots=0.1 \
  --MaxDollarRiskPerTrade=100.0 \
  --MaxSpreadPips=6.0
