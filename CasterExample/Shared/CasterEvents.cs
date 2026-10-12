namespace CasterExample;

/// <summary>Describes a state-machine transition published by the caster simulation.</summary>
/// <param name="Machine">Names the caster equipment represented by this transition.</param>
/// <param name="Previous">Names the state that was active before the transition.</param>
/// <param name="Current">Names the state entered by the transition.</param>
/// <param name="AtUtc">Records when the transition occurred in UTC.</param>
public sealed record StateChanged(string Machine, string Previous, string Current, DateTimeOffset AtUtc);

/// <summary>Describes the weight loaded into the ladle on the turret.</summary>
/// <param name="NetWeightLb">Gives the ladle net weight in pounds.</param>
public sealed record TurretLoaded(double NetWeightLb);

/// <summary>Describes when the ladle opens and starts feeding the tundish.</summary>
/// <param name="TimeOpenedUtc">Records when the ladle opened in UTC.</param>
public sealed record TurretOpened(DateTimeOffset TimeOpenedUtc);

/// <summary>Describes the beginning of a casting sequence.</summary>
/// <param name="TimeOpenedUtc">Records the ladle opening time in UTC.</param>
/// <param name="NumberStrands">Gives the count of active strands.</param>
public sealed record CastingStarted(DateTimeOffset TimeOpenedUtc, int NumberStrands);

/// <summary>Reports tundish mass after incoming steel and strand consumption are applied.</summary>
/// <param name="NetWeightLb">Gives the remaining tundish mass in pounds.</param>
/// <param name="AddedLb">Gives mass added from the ladle in this step.</param>
/// <param name="CastLb">Gives mass consumed by strand movement in this step.</param>
/// <param name="ElapsedMinutes">Gives elapsed simulated minutes since opening.</param>
public sealed record TundishWeightChanged(double NetWeightLb, double AddedLb, double CastLb, double ElapsedMinutes);

/// <summary>Identifies one foot-long section produced by one strand.</summary>
/// <param name="Id">Uniquely identifies this section event.</param>
/// <param name="StrandId">Identifies the strand that produced the section.</param>
/// <param name="Counter">Counts completed one-foot sections for this strand.</param>
/// <param name="CounterInches">Gives the strand counter position in inches.</param>
/// <param name="NetWeightLb">Gives the nominal section weight in pounds.</param>
public sealed record SectionProduced(Guid Id, int StrandId, long Counter, double CounterInches, double NetWeightLb);

/// <summary>Explains why the casting sequence ended.</summary>
/// <param name="Reason">Describes why the caster stopped.</param>
/// <param name="RemainingTundishWeightLb">Gives tundish inventory left in pounds.</param>
/// <param name="ElapsedMinutes">Gives elapsed simulated minutes since opening.</param>
public sealed record CastingEnded(string Reason, double RemainingTundishWeightLb, double ElapsedMinutes);
