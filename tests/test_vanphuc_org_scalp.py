"""Run the cBot's session, range and stop calculations against concrete C# cases."""
import shutil
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
SOURCE = (ROOT / "cBot" / "VanPhucOrgScalpBot.cs").read_text(encoding="utf-8")


def extract(signature):
    start = SOURCE.index(signature)
    opening = SOURCE.index("{", start)
    depth = 1
    for index in range(opening + 1, len(SOURCE)):
        depth += (SOURCE[index] == "{") - (SOURCE[index] == "}")
        if depth == 0:
            return SOURCE[start:index + 1]
    raise AssertionError(signature)


def test_session_range_and_ladder_in_csharp(tmp_path):
    if not shutil.which("dotnet"):
        pytest.skip("dotnet SDK not available")
    methods = "\n".join(extract(name) for name in (
        "private static DateTime SessionOpen(", "private bool TryRange(",
        "private static double LockedPips(", "private bool Momentum("))
    program = r'''
using System;
class BarsStub { public DateTime[] OpenTimes; public double[] HighPrices, LowPrices, ClosePrices; public int Count => OpenTimes.Length; }
class SymbolStub { public double TickSize = 0.01; }
class Probe {
    int OrMinutes = 15; BarsStub Bars; SymbolStub Symbol = new SymbolStub(); double KalmanQ = 0.01, KalmanR = 1;
    METHODS
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Main() {
        Check(SessionOpen(new DateTime(2026, 1, 5, 16, 0, 0)).Hour == 14, "winter");
        Check(SessionOpen(new DateTime(2026, 7, 5, 16, 0, 0)).Hour == 13, "summer");
        Check(SessionOpen(new DateTime(2026, 3, 8, 6, 59, 0)).Hour == 14, "DST before");
        Check(SessionOpen(new DateTime(2026, 3, 8, 7, 0, 0)).Hour == 13, "DST after");
        Check(LockedPips(0.9, 100, 2, 1.5, .5) == 2, "BE + N");
        Check(LockedPips(1.99, 100, 2, 1.5, .5) == 2, "hold step");
        Check(LockedPips(2, 100, 2, 1.5, .5) == 52, "first step");
        Check(LockedPips(2.5, 100, 2, 1.5, .5) == 102, "second step");
        var p = new Probe(); var t = new DateTime(2026, 1, 5, 14, 30, 0);
        p.Bars = new BarsStub { OpenTimes = new[] {t, t.AddMinutes(5), t.AddMinutes(10), t.AddMinutes(15)},
            HighPrices = new[] {110.0, 112.0, 111.0, 999.0}, LowPrices = new[] {100.0, 101.0, 102.0, 1.0}};
        Check(p.TryRange(t, out double hi, out double lo) && hi == 112 && lo == 100, "closed OR");
        p.Bars.OpenTimes[1] = t.AddMinutes(6);
        Check(!p.TryRange(t, out hi, out lo), "missing/misaligned bar must fail closed");
        int n = 100;
        p.Bars = new BarsStub { OpenTimes = new DateTime[n], ClosePrices = new double[n], HighPrices = new double[n], LowPrices = new double[n] };
        for (int i = 0; i < n; i++) { p.Bars.ClosePrices[i] = 100 + i * 0.1; p.Bars.HighPrices[i] = p.Bars.ClosePrices[i] + 0.5; p.Bars.LowPrices[i] = p.Bars.ClosePrices[i] - 0.5; }
        Check(p.Momentum(out double atr, out double up, out double acc) && atr > 0 && up > 0, "upward momentum");
        for (int i = 0; i < n; i++) { p.Bars.ClosePrices[i] = 200 - p.Bars.ClosePrices[i]; p.Bars.HighPrices[i] = p.Bars.ClosePrices[i] + 0.5; p.Bars.LowPrices[i] = p.Bars.ClosePrices[i] - 0.5; }
        Check(p.Momentum(out atr, out double down, out double downAcc) && Math.Abs(up + down) < 1e-8 && Math.Abs(acc + downAcc) < 1e-8, "mirrored momentum");
    }
}
'''.replace("METHODS", methods)
    (tmp_path / "Probe.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
        '<TargetFramework>net6.0</TargetFramework></PropertyGroup></Project>', encoding="utf-8")
    (tmp_path / "Program.cs").write_text(program, encoding="utf-8")
    result = subprocess.run(["dotnet", "run", "--project", str(tmp_path / "Probe.csproj")],
                            capture_output=True, text=True, timeout=90)
    assert result.returncode == 0, result.stdout + result.stderr
