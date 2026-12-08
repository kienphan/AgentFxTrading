#!/usr/bin/env bash
# cbot-live-uk100-orb-re2 - exact live run command (exported from running container 2026-12-05 03:17:10Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | UK100 m15 | BotId uk100_re2
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-uk100-orb-re2
set -euo pipefail

docker run -d \
  --name cbot-live-uk100-orb-re2 \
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
  --symbol=UK100 \
  --BotId=uk100_re2 \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --OpeningRangeMinutes=15 \
  --TickBufferPips=0.5 \
  --MaType=Ema \
  --MaFastLength=10 \
  --MaSlowLength=20 \
  --TrendFilterMode=PriceVsMa \
  --MaxMaDistanceAtrMult=1.5 \
  --WhipsawGuardEnabled=true \
  --WhipsawWindowMinutes=0 \
  --MaxEntryWindowMinutes=180 \
  --EntryDelayMinutes=30 \
  --SessionOpenHourWinterUtc=8 \
  --SessionOpenMinute=0 \
  --SessionDstRule=Europe \
  --EodFlattenHourWinterUtc=16 \
  --EodFlattenMinute=25 \
  --MinOrWidthPips=60 \
  --MinSlPips=50 \
  --DailyAtrMultiplier=0.8 \
  --TakeProfitRMultiple=1.5 \
  --MaxSpreadPips=50 \
  --FixedLots=0.3 \
  --MaxDollarRiskPerTrade=150 \
  --EnableTrading=true
