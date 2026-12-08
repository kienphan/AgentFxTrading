#!/usr/bin/env bash
# cbot-live-eurjpy-orb - exact live run command (exported from running container 2026-12-05 03:17:36Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | EURJPY m15 | BotId orb_eurjpy
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-eurjpy-orb
set -euo pipefail

docker run -d \
  --name cbot-live-eurjpy-orb \
  --restart unless-stopped \
  --network host \
  -v /root:/root \
  -v /root/AgentFxTrading:/workspace \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrbBot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --symbol=EURJPY \
  --period=m15 \
  --full-access \
  --BotId=orb_eurjpy \
  --AccountLabel=live \
  --SessionOpenHourWinterUtc=0 \
  --SessionOpenMinute=0 \
  --SessionDstRule=Europe \
  --OpeningRangeMinutes=15 \
  --EodFlattenHourWinterUtc=16 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=10.0 \
  --BufferPips=2.0 \
  --StopMode=DailyAtr \
  --DailyAtrMultiplier=0.5 \
  --MinSlPips=15.0 \
  --TakeProfitRMultiple=1.5 \
  --BreakevenTriggerR=1.0 \
  --BreakevenOffsetPips=3.0 \
  --MaxSpreadPips=5.0 \
  --FixedLots=0.1 \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report
