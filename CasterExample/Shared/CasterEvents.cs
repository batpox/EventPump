namespace CasterExample;

/// <summary>Describes an equipment state transition in simulation time.</summary>
/// <param name="Machine">Names the equipment whose state changed.</param>
/// <param name="Previous">Names the state that was active before the transition.</param>
/// <param name="Current">Names the state entered by the transition.</param>
/// <param name="AtUtc">Records when the event was published in UTC.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of the transition.</param>
public sealed record StateChanged(
    string Machine,
    string Previous,
    string Current,
    DateTimeOffset AtUtc,
    double SimulationMinute);

/// <summary>Describes a ladle loaded onto the turret.</summary>
/// <param name="NetWeightLb">Gives the ladle net weight in pounds.</param>
/// <param name="LadleNumber">Identifies this ladle in the casting sequence.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of loading.</param>
public sealed record TurretLoaded(double NetWeightLb, int LadleNumber, double SimulationMinute);

/// <summary>Describes when a ladle opens and starts feeding the tundish.</summary>
/// <param name="TimeOpenedUtc">Records the ladle opening time in UTC.</param>
/// <param name="LadleNumber">Identifies this ladle in the casting sequence.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of opening.</param>
public sealed record TurretOpened(
    DateTimeOffset TimeOpenedUtc,
    int LadleNumber,
    double SimulationMinute);

/// <summary>Describes the beginning of a casting sequence.</summary>
/// <param name="TimeOpenedUtc">Records the first ladle opening time in UTC.</param>
/// <param name="NumberStrands">Gives the count of active strands.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute casting starts.</param>
public sealed record CastingStarted(
    DateTimeOffset TimeOpenedUtc,
    int NumberStrands,
    double SimulationMinute);

/// <summary>Reports tundish mass after ladle inflow and strand consumption are applied.</summary>
/// <param name="NetWeightLb">Gives the remaining tundish mass in pounds.</param>
/// <param name="AddedLb">Gives mass added from the ladle in this step.</param>
/// <param name="CastLb">Gives mass consumed by strand movement in this step.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of the update.</param>
public sealed record TundishWeightChanged(
    double NetWeightLb,
    double AddedLb,
    double CastLb,
    double SimulationMinute);

/// <summary>Identifies one foot-long section produced by one strand.</summary>
/// <param name="Id">Uniquely identifies this section event.</param>
/// <param name="StrandId">Identifies the strand that produced the section.</param>
/// <param name="Counter">Counts completed one-foot sections for this strand.</param>
/// <param name="CounterInches">Gives the strand counter position in inches.</param>
/// <param name="NetWeightLb">Gives the nominal section weight in pounds.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of production.</param>
public sealed record SectionProduced(
    Guid Id,
    int StrandId,
    long Counter,
    double CounterInches,
    double NetWeightLb,
    double SimulationMinute);

/// <summary>Reports that a ladle has been emptied.</summary>
/// <param name="LadleNumber">Identifies the emptied ladle.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute when it emptied.</param>
public sealed record LadleEmpty(int LadleNumber, double SimulationMinute);

/// <summary>Reports the start of an automatic ladle replacement.</summary>
/// <param name="EmptyLadleNumber">Identifies the ladle being removed.</param>
/// <param name="NextLadleNumber">Identifies the next ladle in the sequence.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of the changeover.</param>
public sealed record LadleChangeStarted(
    int EmptyLadleNumber,
    int NextLadleNumber,
    double SimulationMinute);

/// <summary>Records the strand counter when that strand enters tailout.</summary>
/// <param name="StrandId">Identifies the strand.</param>
/// <param name="TailCounterFeet">Gives the counter position in feet at tailout.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of tailout.</param>
public sealed record TailoutStarted(int StrandId, double TailCounterFeet, double SimulationMinute);

/// <summary>Explains why the casting sequence ended or stopped.</summary>
/// <param name="Reason">Describes why the caster stopped.</param>
/// <param name="RemainingTundishWeightLb">Gives tundish inventory left in pounds.</param>
/// <param name="SimulationMinute">Records the virtual simulation minute of the stop.</param>
/// <param name="TotalStrandFeet">Gives the final strand counter position in feet.</param>
public sealed record CastingEnded(
    string Reason,
    double RemainingTundishWeightLb,
    double SimulationMinute,
    double TotalStrandFeet);
