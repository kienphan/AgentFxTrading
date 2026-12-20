"""Execute the actual C# risk and OR reconstruction methods with small cTrader doubles."""
import shutil
import subprocess
from pathlib import Path

import pytest


ROOT = Path(__file__).resolve().parents[1]


def method(source, signature):
    start = source.index(signature)
    opening = source.index("{", start)
    depth = 1
    for i in range(opening + 1, len(source)):
        depth += (source[i] == "{") - (source[i] == "}")
        if depth == 0:
            return source[start:i + 1]
    raise AssertionError(signature)


@pytest.mark.parametrize("filename", ["OrbBot.cs", "OrbRE2Bot.cs"])
def test_actual_csharp_risk_and_reconstruction(filename, tmp_path):
    if not shutil.which("dotnet"):
        pytest.skip("dotnet SDK unavailable")
    source = (ROOT / "cBot" / filename).read_text(encoding="utf-8")
    methods = "\n".join(method(source, s) for s in (
        "private double VolumeForRisk(", "private int ClosedBarIndex()",
        "private TimeSpan BarSpan()", "private void FinalizeOr()",
        "private void BackfillOrFromHistory()"))
    program = r'''
using System;
enum RoundingMode { Down }
class SymbolStub {
    public double PipValue = 1, PipSize = 1, LotSize = 100, VolumeInUnitsMin = 1, VolumeInUnitsMax = 10000;
    public double NormalizeVolumeInUnits(double v, RoundingMode m) => Math.Floor(v);
}
class AccountStub { public double Balance = 10000; }
class BarStub { public DateTime OpenTime; }
class BarsStub {
    public DateTime[] OpenTimes;
    public double[] HighPrices, LowPrices;
    public int Count => OpenTimes.Length;
    public BarStub this[int i] => new BarStub { OpenTime = OpenTimes[i] };
}
class ServerStub { public DateTime Time; }
class Probe {
    SymbolStub Symbol = new SymbolStub(); AccountStub Account = new AccountStub();
    ServerStub Server = new ServerStub();
    double RiskPerTradePercent = 1, FixedLots = 1, MaxAllowedLots = 5, MaxDollarRiskPerTrade = 100;
    double MinOrWidthPips = 0, _orHigh, _orLow;
    bool _orFinalized, _orHadWindow, _orValid; int _orBarCount;
    DateTime _sessionDate = new DateTime(2026, 1, 5);
    BarsStub Bars;
    TimeSpan _barSpan = TimeSpan.Zero;
    DateTime SessionOpenUtc(DateTime t) => _sessionDate.AddHours(8);
    DateTime OrWindowEndUtc(DateTime t) => t.AddMinutes(15);
    void Print(string s) { }
    METHODS
    void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    public void Run() {
        string refusal; double risk;
        Check(VolumeForRisk(1, out risk, out refusal) == 100, "valid fixed lot");
        Check(VolumeForRisk(1.02, out risk, out refusal) == 0, "fixed dollar cap is strict");
        Check(VolumeForRisk(2, out risk, out refusal) == 0 && refusal != null, "fixed dollar cap");
        MaxDollarRiskPerTrade = 0; MaxAllowedLots = 0.5;
        Check(VolumeForRisk(1, out risk, out refusal) == 0 && refusal != null, "fixed lot cap");
        FixedLots = 0; MaxAllowedLots = 5; MaxDollarRiskPerTrade = 100;
        Check(VolumeForRisk(1, out risk, out refusal) == 100, "dynamic lot");
        var t = _sessionDate.AddHours(8);
        Server.Time = t.AddMinutes(15).AddSeconds(3);
        Bars = new BarsStub { OpenTimes = new[] { t, t.AddMinutes(5), t.AddMinutes(10), t.AddMinutes(15) },
            HighPrices = new[] { 120.0, 110.0, 111.0, 999.0 },
            LowPrices = new[] { 90.0, 100.0, 101.0, 1.0 } };
        _orHadWindow = true; _orHigh = 111; _orLow = 100; _orBarCount = 2;
        FinalizeOr();
        Check(_orValid && _orHigh == 120 && _orLow == 90 && _orBarCount == 3,
              "restart must restore earlier closed bars without including forming bar");

        // ClosedBarIndex: a forming bar at the end is stepped back; a closed last bar is kept.
        _barSpan = TimeSpan.Zero;
        Bars = new BarsStub { OpenTimes = new[] { t, t.AddMinutes(5), t.AddMinutes(10), t.AddMinutes(15) },
            HighPrices = new double[4], LowPrices = new double[4] };
        Check(ClosedBarIndex() == 2, "forming last bar is stepped back");
        _barSpan = TimeSpan.Zero;
        Bars = new BarsStub { OpenTimes = new[] { t, t.AddMinutes(5), t.AddMinutes(10) },
            HighPrices = new double[3], LowPrices = new double[3] };
        Check(ClosedBarIndex() == 2, "closed last bar is kept when no forming bar is present");

        // Backfill must include the last OR bar when it is the last closed bar in Bars.
        _barSpan = TimeSpan.Zero;
        Bars = new BarsStub {
            OpenTimes = new[] { t.AddMinutes(-15), t },
            HighPrices = new[] { 130.0, 120.0 },
            LowPrices = new[] { 80.0, 90.0 } };
        Server.Time = t.AddMinutes(15).AddSeconds(3);
        _orFinalized = false; _orHadWindow = false; _orValid = false; _orBarCount = 0;
        _orHigh = double.MinValue; _orLow = double.MaxValue;
        FinalizeOr();
        Check(_orValid && _orHigh == 120 && _orLow == 90 && _orBarCount == 1,
              "last OR bar kept when cTrader omits the new bar");
    }
    static void Main() { new Probe().Run(); }
}
'''.replace("METHODS", methods)
    (tmp_path / "Probe.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
        '<TargetFramework>net6.0</TargetFramework></PropertyGroup></Project>', encoding="utf-8")
    (tmp_path / "Program.cs").write_text(program, encoding="utf-8")
    result = subprocess.run(["dotnet", "run", "--project", str(tmp_path / "Probe.csproj")],
                            capture_output=True, text=True, timeout=90)
    assert result.returncode == 0, result.stdout + result.stderr
