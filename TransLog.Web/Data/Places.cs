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
