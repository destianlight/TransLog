using System.ComponentModel.DataAnnotations;

namespace TransLog.Web.Data;

/// <summary>Part 9g: which service gave an address. Stored as a number; never reorder.</summary>
public enum AddressSource
{
    None = 0,

    /// <summary>TransLog's own Geo service (trans-log-geo.duckdns.org, OpenStreetMap data).</summary>
    Geo = 1,

    /// <summary>The free OpenStreetMap service (nominatim.openstreetmap.org).</summary>
    Nominatim = 2,

    /// <summary>Geoapify (OpenStreetMap data, needs a key).</summary>
    Geoapify = 3,
}

/// <summary>Part 9g: a row with a phone location and its address (slip photo, note, location step of a note).</summary>
public interface IHasAddress
{
    decimal? Latitude { get; }

    decimal? Longitude { get; }

    string? Address { get; }

    AddressSource AddressSource { get; }
}

/// <summary>
/// Part 9g: an address found for a point, kept so the next slip or note within 50 m (and under 6 months old) gets it
/// without asking a service again. Shared by all companies: it holds only a point and its address, never who was there.
/// Platform table: no tenant filter. Never edited; an old one is simply not used any more.
/// </summary>
public class KnownPlace
{
    public int Id { get; set; }

    public decimal Latitude { get; set; }

    public decimal Longitude { get; set; }

    [MaxLength(300)]
    public string Address { get; set; } = "";

    public AddressSource Source { get; set; }

    /// <summary>The Geo service found no road within 100 m (the address names the nearest place).</summary>
    public bool Approximate { get; set; }

    /// <summary>UTC.</summary>
    public DateTime FoundAt { get; set; }
}

/// <summary>Part 9g fix 1: what a row got an address from. Stored as a number; never reorder.</summary>
public enum AddressOutcome
{
    /// <summary>A saved address within 50 m (no service asked).</summary>
    SavedReused = 1,

    Geo = 2,

    Nominatim = 3,

    Geoapify = 4,

    /// <summary>The services answered but have no address there.</summary>
    NothingHere = 5,

    /// <summary>Every service that was on failed (tried again later).</summary>
    Failed = 6,
}

/// <summary>Part 9g fix 1: which kind of row a lookup was for.</summary>
public enum AddressKind
{
    SlipPhoto = 1,

    Note = 2,

    NoteStep = 3,
}

/// <summary>
/// Part 9g fix 1: one address lookup, for SysAdmins only (SysAdmin › Addresses › Last 100 lookups): what was asked, which
/// service answered, and the steps on the way ("Geo: failed (no answer within 3 s) 3012 ms; Nominatim: found 420 ms").
/// Platform table, no tenant filter; the newest 1 000 are kept.
/// </summary>
public class AddressLog
{
    public int Id { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }

    public AddressKind Kind { get; set; }

    /// <summary>The slip (capture) number, or the note number (for a note step too). No FK: the log must not depend on those rows.</summary>
    public int RowId { get; set; }

    public int CompanyId { get; set; }

    public decimal Latitude { get; set; }

    public decimal Longitude { get; set; }

    public AddressOutcome Outcome { get; set; }

    /// <summary>The address found (empty when none).</summary>
    [MaxLength(300)]
    public string Address { get; set; } = "";

    [MaxLength(600)]
    public string Trail { get; set; } = "";

    /// <summary>Milliseconds the whole lookup took.</summary>
    public int Ms { get; set; }

    /// <summary>The try number of this row (1 = first).</summary>
    public int Attempt { get; set; }
}
