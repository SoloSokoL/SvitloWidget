using SvitloWidget.Core.Models;

namespace SvitloWidget.Core.Providers;

/// <summary>
/// Built-in test provider with fictional schedules and an accelerated demo cycle.
/// </summary>
public sealed class MockScheduleProvider : IPowerScheduleProvider
{
    private readonly Func<MockScenario> _scenarioAccessor;
    private DateTimeOffset _anchorTime;
    private MockScenario _lastScenario;

    public MockScheduleProvider(Func<MockScenario> scenarioAccessor, DateTimeOffset? initialTime = null)
    {
        _scenarioAccessor = scenarioAccessor;
        _lastScenario = scenarioAccessor();
        _anchorTime = initialTime ?? DateTimeOffset.Now;
    }

    public string Name => "Тестовий режим";

    public Task<ScheduleSnapshot> GetScheduleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scenario = _scenarioAccessor();
        if (scenario != _lastScenario)
        {
            _lastScenario = scenario;
            _anchorTime = now;
        }

        if (scenario == MockScenario.AcceleratedDemoCycle)
        {
            return Task.FromResult(BuildDemoCycleSnapshot(now));
        }

        var snapshot = scenario switch
        {
            MockScenario.PowerOnFar => new ScheduleSnapshot(
                SourceName: $"{Name} (Світло є)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(_anchorTime.AddHours(-4), _anchorTime.AddHours(-2)),
                    new OutageSlot(_anchorTime.AddHours(2).AddMinutes(30), _anchorTime.AddHours(6))
                ]),

            MockScenario.OutageApproaching => new ScheduleSnapshot(
                SourceName: $"{Name} (Скоро відключення)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(_anchorTime.AddHours(-3), _anchorTime.AddHours(-1)),
                    new OutageSlot(_anchorTime.AddMinutes(15), _anchorTime.AddHours(3).AddMinutes(15))
                ]),

            MockScenario.PowerOff => new ScheduleSnapshot(
                SourceName: $"{Name} (Відключення)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(_anchorTime.AddMinutes(-45), _anchorTime.AddHours(1).AddMinutes(30)),
                    new OutageSlot(_anchorTime.AddHours(5), _anchorTime.AddHours(8))
                ]),

            MockScenario.EmergencyOutage => new ScheduleSnapshot(
                SourceName: $"{Name} (Аварійне)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(_anchorTime.AddMinutes(-20), _anchorTime.AddHours(2), OutageSlotKind.Emergency)
                ],
                IsEmergencyActive: true,
                EmergencyMessage: "Екстрене аварійне відключення у мережі"),

            _ => new ScheduleSnapshot(Name, now, [])
        };

        return Task.FromResult(snapshot);
    }

    private ScheduleSnapshot BuildDemoCycleSnapshot(DateTimeOffset now)
    {
        // 40-second repeating loop: 0-9s Green, 10-19s Yellow, 20-29s Red, 30-39s Emergency
        var elapsedSeconds = Math.Max(0, (now - _anchorTime).TotalSeconds) % 40.0;

        if (elapsedSeconds < 10)
        {
            var remaining = TimeSpan.FromMinutes(120 - elapsedSeconds * 6);
            return new ScheduleSnapshot(
                SourceName: $"{Name} (Демо: Зелений)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(now.AddHours(-3), now.AddHours(-1)),
                    new OutageSlot(now + remaining, now + remaining + TimeSpan.FromHours(2))
                ]);
        }

        if (elapsedSeconds < 20)
        {
            var phase = elapsedSeconds - 10;
            var remaining = TimeSpan.FromMinutes(Math.Max(1, 28 - phase * 2.5));
            return new ScheduleSnapshot(
                SourceName: $"{Name} (Демо: Жовтий)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(now.AddHours(-2), now.AddMinutes(-35)),
                    new OutageSlot(now + remaining, now + remaining + TimeSpan.FromHours(2))
                ]);
        }

        if (elapsedSeconds < 30)
        {
            var phase = elapsedSeconds - 20;
            var elapsedOutage = TimeSpan.FromMinutes(10 + phase * 10);
            var remainingOutage = TimeSpan.FromMinutes(Math.Max(5, 110 - phase * 10));
            return new ScheduleSnapshot(
                SourceName: $"{Name} (Демо: Червоний)",
                RetrievedAt: now,
                Outages:
                [
                    new OutageSlot(now - elapsedOutage, now + remainingOutage)
                ]);
        }

        return new ScheduleSnapshot(
            SourceName: $"{Name} (Демо: Аварія)",
            RetrievedAt: now,
            Outages:
            [
                new OutageSlot(now.AddMinutes(-15), now.AddHours(2), OutageSlotKind.Emergency)
            ],
            IsEmergencyActive: true,
            EmergencyMessage: "Демонстрація аварійного відключення");
    }
}
