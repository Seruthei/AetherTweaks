using System;
using System.Collections.Generic;

namespace AetherTweaks.Tweaks;

/// <summary>Materia to flag: any of the chosen kinds, at any of the chosen levels.</summary>
[Serializable]
public class MateriaFilter
{
    /// <summary>What the materia raises (BaseParam ids). None chosen means every kind, but only once a level is chosen: a new filter flags nothing.</summary>
    public List<int> Stats { get; set; } = new();
    /// <summary>Counted from 0 (11 = XII). None chosen means every level.</summary>
    public List<int> Grades { get; set; } = new();
    /// <summary>Flag with the red X instead of the green tick.</summary>
    public bool Cross { get; set; }

    internal bool Matches(MeldRules.Gem gem) => (Stats.Count > 0 || Grades.Count > 0)
        && (Stats.Count == 0 || Stats.Contains(gem.Stat)) && (Grades.Count == 0 || Grades.Contains(gem.Grade));
}
