#!/usr/bin/env bash
# cbot-live-usdjpy-orb - exact live run command (exported from running container 2026-12-05 03:18:18Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | USDJPY m15 | BotId orb_usdjpy
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-usdjpy-orb
set -euo pipefail

docker run -d \
  --name cbot-live-usdjpy-orb \
  --restart unless-stopped \
  --network host \
  -v /root/AgentFxTrading:/workspace \
  -v /root:/root \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrbBot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --symbol=USDJPY \
  --period=m15 \
  --full-access \
  --BotId=orb_usdjpy \
  --AccountLabel=live \
  --SessionOpenHourWinterUtc=0 \
  --SessionOpenMinute=0 \
  --SessionDstRule=Europe \
  --OpeningRangeMinutes=15 \
  --EodFlattenHourWinterUtc=16 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=8.0 \
  --BufferPips=2.0 \
  --StopMode=DailyAtr \
  --DailyAtrMultiplier=0.5 \
  --MinSlPips=12.0 \
  --TakeProfitRMultiple=1.5 \
  --BreakevenTriggerR=1.0 \
  --BreakevenOffsetPips=2.5 \
  --MaxSpreadPips=3.0 \
  --FixedLots=0.1 \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report
