using System;
using RadioEmblema.Core.Models;

namespace RadioEmblema.Core.Utilities;

/// <summary>
/// Conocimiento geográfico de España: relación provincia–comunidad (códigos INE e ISO 3166-2:ES),
/// nombres oficiales, resolución de nombres libres (castellano, lenguas cooficiales e inglés, tal y como
/// aparecen en Radio-Browser) y validación de coordenadas en Península, Baleares, Canarias, Ceuta y Melilla.
/// </summary>
/// <remarks>
/// Las tablas son arrays estáticos de solo lectura creados una vez. Las búsquedas por nombre normalizan
/// la entrada en la pila (<c>stackalloc</c>) y recorren las tablas linealmente: O(n) con n ≈ 250 alias,
/// sin asignaciones. Se usan en carga/sincronización, no en rutas de audio.
/// </remarks>
public static class GeoSpainValidator
{
    private static readonly CommunityInfo[] Communities =
    {
        new(AutonomousCommunity.Andalucia, "AN", "Andalucía", new[] { "andalucia", "andalusia", "junta de andalucia" }),
        new(AutonomousCommunity.Aragon, "AR", "Aragón", new[] { "aragon", "arago" }),
        new(AutonomousCommunity.Asturias, "AS", "Principado de Asturias", new[] { "asturias", "principado de asturias", "asturies" }),
        new(AutonomousCommunity.IllesBalears, "IB", "Illes Balears", new[] { "illes balears", "islas baleares", "baleares", "balears", "balearic islands" }),
        new(AutonomousCommunity.Canarias, "CN", "Canarias", new[] { "canarias", "islas canarias", "canary islands" }),
        new(AutonomousCommunity.Cantabria, "CB", "Cantabria", new[] { "cantabria" }),
        new(AutonomousCommunity.CastillaYLeon, "CL", "Castilla y León", new[] { "castilla y leon", "castile and leon", "castilla leon" }),
        new(AutonomousCommunity.CastillaLaMancha, "CM", "Castilla-La Mancha", new[] { "castilla la mancha", "castile la mancha" }),
        new(AutonomousCommunity.Cataluna, "CT", "Cataluña", new[] { "cataluna", "catalunya", "catalonia", "cataluna catalunya" }),
        new(AutonomousCommunity.Extremadura, "EX", "Extremadura", new[] { "extremadura" }),
        new(AutonomousCommunity.Galicia, "GA", "Galicia", new[] { "galicia", "galiza" }),
        new(AutonomousCommunity.Madrid, "MD", "Comunidad de Madrid", new[] { "comunidad de madrid", "community of madrid", "madrid community" }),
        new(AutonomousCommunity.Murcia, "MC", "Región de Murcia", new[] { "region de murcia", "region of murcia" }),
        new(AutonomousCommunity.Navarra, "NC", "Comunidad Foral de Navarra", new[] { "comunidad foral de navarra", "nafarroa", "navarre" }),
        new(AutonomousCommunity.PaisVasco, "PV", "País Vasco", new[] { "pais vasco", "euskadi", "basque country", "euskal herria" }),
        new(AutonomousCommunity.LaRioja, "RI", "La Rioja", new[] { "la rioja comunidad" }),
        new(AutonomousCommunity.ComunitatValenciana, "VC", "Comunitat Valenciana", new[] { "comunitat valenciana", "comunidad valenciana", "valencian community", "pais valencia" }),
        new(AutonomousCommunity.Ceuta, "CE", "Ceuta", new[] { "ciudad autonoma de ceuta" }),
        new(AutonomousCommunity.Melilla, "ML", "Melilla", new[] { "ciudad autonoma de melilla" }),
    };

    private static readonly ProvinceInfo[] Provinces =
    {
        new(Province.Alava, AutonomousCommunity.PaisVasco, "Araba/Álava", new[] { "alava", "araba", "vitoria", "vitoria gasteiz" }),
        new(Province.Albacete, AutonomousCommunity.CastillaLaMancha, "Albacete", new[] { "albacete" }),
        new(Province.Alicante, AutonomousCommunity.ComunitatValenciana, "Alicante/Alacant", new[] { "alicante", "alacant" }),
        new(Province.Almeria, AutonomousCommunity.Andalucia, "Almería", new[] { "almeria" }),
        new(Province.Avila, AutonomousCommunity.CastillaYLeon, "Ávila", new[] { "avila" }),
        new(Province.Badajoz, AutonomousCommunity.Extremadura, "Badajoz", new[] { "badajoz", "merida" }),
        new(Province.IllesBalears, AutonomousCommunity.IllesBalears, "Illes Balears", new[] { "illes balears", "islas baleares", "baleares", "balears", "mallorca", "menorca", "ibiza", "eivissa", "formentera", "palma", "palma de mallorca" }),
        new(Province.Barcelona, AutonomousCommunity.Cataluna, "Barcelona", new[] { "barcelona" }),
        new(Province.Burgos, AutonomousCommunity.CastillaYLeon, "Burgos", new[] { "burgos" }),
        new(Province.Caceres, AutonomousCommunity.Extremadura, "Cáceres", new[] { "caceres" }),
        new(Province.Cadiz, AutonomousCommunity.Andalucia, "Cádiz", new[] { "cadiz", "jerez", "jerez de la frontera", "algeciras" }),
        new(Province.Castellon, AutonomousCommunity.ComunitatValenciana, "Castellón/Castelló", new[] { "castellon", "castello", "castellon de la plana", "castello de la plana" }),
        new(Province.CiudadReal, AutonomousCommunity.CastillaLaMancha, "Ciudad Real", new[] { "ciudad real" }),
        new(Province.Cordoba, AutonomousCommunity.Andalucia, "Córdoba", new[] { "cordoba" }),
        new(Province.ACoruna, AutonomousCommunity.Galicia, "A Coruña", new[] { "a coruna", "la coruna", "coruna", "santiago de compostela", "ferrol" }),
        new(Province.Cuenca, AutonomousCommunity.CastillaLaMancha, "Cuenca", new[] { "cuenca" }),
        new(Province.Girona, AutonomousCommunity.Cataluna, "Girona", new[] { "girona", "gerona" }),
        new(Province.Granada, AutonomousCommunity.Andalucia, "Granada", new[] { "granada" }),
        new(Province.Guadalajara, AutonomousCommunity.CastillaLaMancha, "Guadalajara", new[] { "guadalajara" }),
        new(Province.Gipuzkoa, AutonomousCommunity.PaisVasco, "Gipuzkoa", new[] { "gipuzkoa", "guipuzcoa", "donostia", "san sebastian", "donostia san sebastian" }),
        new(Province.Huelva, AutonomousCommunity.Andalucia, "Huelva", new[] { "huelva" }),
        new(Province.Huesca, AutonomousCommunity.Aragon, "Huesca", new[] { "huesca", "osca" }),
        new(Province.Jaen, AutonomousCommunity.Andalucia, "Jaén", new[] { "jaen" }),
        new(Province.Leon, AutonomousCommunity.CastillaYLeon, "León", new[] { "leon", "ponferrada" }),
        new(Province.Lleida, AutonomousCommunity.Cataluna, "Lleida", new[] { "lleida", "lerida" }),
        new(Province.LaRioja, AutonomousCommunity.LaRioja, "La Rioja", new[] { "la rioja", "rioja", "logrono" }),
        new(Province.Lugo, AutonomousCommunity.Galicia, "Lugo", new[] { "lugo" }),
        new(Province.Madrid, AutonomousCommunity.Madrid, "Madrid", new[] { "madrid" }),
        new(Province.Malaga, AutonomousCommunity.Andalucia, "Málaga", new[] { "malaga", "marbella" }),
        new(Province.Murcia, AutonomousCommunity.Murcia, "Murcia", new[] { "murcia", "cartagena" }),
        new(Province.Navarra, AutonomousCommunity.Navarra, "Navarra", new[] { "navarra", "pamplona", "irunea", "pamplona irunea" }),
        new(Province.Ourense, AutonomousCommunity.Galicia, "Ourense", new[] { "ourense", "orense" }),
        new(Province.Asturias, AutonomousCommunity.Asturias, "Asturias", new[] { "asturias", "principado de asturias", "oviedo", "gijon", "xixon", "aviles" }),
        new(Province.Palencia, AutonomousCommunity.CastillaYLeon, "Palencia", new[] { "palencia" }),
        new(Province.LasPalmas, AutonomousCommunity.Canarias, "Las Palmas", new[] { "las palmas", "las palmas de gran canaria", "gran canaria", "lanzarote", "fuerteventura" }),
        new(Province.Pontevedra, AutonomousCommunity.Galicia, "Pontevedra", new[] { "pontevedra", "vigo" }),
        new(Province.Salamanca, AutonomousCommunity.CastillaYLeon, "Salamanca", new[] { "salamanca" }),
        new(Province.SantaCruzDeTenerife, AutonomousCommunity.Canarias, "Santa Cruz de Tenerife", new[] { "santa cruz de tenerife", "tenerife", "la palma", "la gomera", "el hierro" }),
        new(Province.Cantabria, AutonomousCommunity.Cantabria, "Cantabria", new[] { "cantabria", "santander", "torrelavega" }),
        new(Province.Segovia, AutonomousCommunity.CastillaYLeon, "Segovia", new[] { "segovia" }),
        new(Province.Sevilla, AutonomousCommunity.Andalucia, "Sevilla", new[] { "sevilla", "seville" }),
        new(Province.Soria, AutonomousCommunity.CastillaYLeon, "Soria", new[] { "soria" }),
        new(Province.Tarragona, AutonomousCommunity.Cataluna, "Tarragona", new[] { "tarragona", "reus" }),
        new(Province.Teruel, AutonomousCommunity.Aragon, "Teruel", new[] { "teruel" }),
        new(Province.Toledo, AutonomousCommunity.CastillaLaMancha, "Toledo", new[] { "toledo", "talavera de la reina" }),
        new(Province.Valencia, AutonomousCommunity.ComunitatValenciana, "Valencia/València", new[] { "valencia" }),
        new(Province.Valladolid, AutonomousCommunity.CastillaYLeon, "Valladolid", new[] { "valladolid" }),
        new(Province.Bizkaia, AutonomousCommunity.PaisVasco, "Bizkaia", new[] { "bizkaia", "vizcaya", "biscay", "bilbao", "bilbo" }),
        new(Province.Zamora, AutonomousCommunity.CastillaYLeon, "Zamora", new[] { "zamora" }),
        new(Province.Zaragoza, AutonomousCommunity.Aragon, "Zaragoza", new[] { "zaragoza", "saragossa" }),
        new(Province.Ceuta, AutonomousCommunity.Ceuta, "Ceuta", new[] { "ceuta" }),
        new(Province.Melilla, AutonomousCommunity.Melilla, "Melilla", new[] { "melilla" }),
    };

    /// <summary>Zonas geográficas válidas (cajas envolventes aproximadas, latitud/longitud WGS84).</summary>
    private static readonly GeoBox[] SpainBoxes =
    {
        new("Península", 35.95, 43.80, -9.35, 3.35),
        new("Illes Balears", 38.60, 40.10, 1.10, 4.35),
        new("Canarias", 27.60, 29.45, -18.20, -13.35),
        new("Ceuta", 35.86, 35.93, -5.39, -5.27),
        new("Melilla", 35.26, 35.32, -2.97, -2.92),
    };

    /// <summary>Número de provincias.</summary>
    public const int ProvinceCount = 52;

    /// <summary>Comunidad a la que pertenece una provincia (O(1)).</summary>
    /// <param name="province">Provincia válida.</param>
    /// <returns>Comunidad autónoma o ciudad autónoma.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si el código no es válido.</exception>
    public static AutonomousCommunity GetCommunity(Province province) => GetProvinceInfo(province).Community;

    /// <summary>Nombre oficial de la provincia.</summary>
    /// <param name="province">Provincia.</param>
    /// <returns>Nombre para mostrar.</returns>
    public static string GetDisplayName(Province province) => GetProvinceInfo(province).DisplayName;

    /// <summary>Nombre oficial de la comunidad.</summary>
    /// <param name="community">Comunidad.</param>
    /// <returns>Nombre para mostrar.</returns>
    public static string GetDisplayName(AutonomousCommunity community) => GetCommunityInfo(community).DisplayName;

    /// <summary>Código ISO 3166-2 sin prefijo (p. ej. «CT»).</summary>
    /// <param name="community">Comunidad.</param>
    /// <returns>Código de dos letras.</returns>
    public static string GetIsoCode(AutonomousCommunity community) => GetCommunityInfo(community).IsoCode;

    /// <summary>Conjunto de provincias de una comunidad.</summary>
    /// <param name="community">Comunidad.</param>
    /// <returns>Provincias que la forman.</returns>
    public static ProvinceSet GetProvinces(AutonomousCommunity community)
    {
        ProvinceSet set = ProvinceSet.Empty;
        foreach (ProvinceInfo p in Provinces)
        {
            if (p.Community == community)
            {
                set = set.With(p.Province);
            }
        }

        return set;
    }

    /// <summary>Conjunto de provincias de varias comunidades.</summary>
    /// <param name="communities">Comunidades.</param>
    /// <returns>Unión de sus provincias.</returns>
    public static ProvinceSet GetProvinces(CommunitySet communities)
    {
        ProvinceSet set = ProvinceSet.Empty;
        foreach (ProvinceInfo p in Provinces)
        {
            if (communities.Contains(p.Community))
            {
                set = set.With(p.Province);
            }
        }

        return set;
    }

    /// <summary>Comunidades a las que pertenecen las provincias de un conjunto.</summary>
    /// <param name="provinces">Provincias.</param>
    /// <returns>Comunidades implicadas.</returns>
    public static CommunitySet GetCommunities(ProvinceSet provinces)
    {
        CommunitySet set = CommunitySet.Empty;
        foreach (Province p in provinces)
        {
            set = set.With(GetCommunity(p));
        }

        return set;
    }

    /// <summary>Indica si un código numérico corresponde a una provincia INE válida (1–52).</summary>
    /// <param name="code">Código.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool IsValidProvinceCode(int code) => code is >= 1 and <= ProvinceCount;

    /// <summary>Interpreta un código de provincia INE en texto («08», «8», «28»).</summary>
    /// <param name="text">Texto.</param>
    /// <param name="province">Provincia resultante.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool TryParseProvinceCode(ReadOnlySpan<char> text, out Province province)
    {
        province = default;
        if (!int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code)
            || !IsValidProvinceCode(code))
        {
            return false;
        }

        province = (Province)code;
        return true;
    }

    /// <summary>Interpreta un código ISO 3166-2:ES de comunidad («CT», «ES-CT», sin distinguir mayúsculas).</summary>
    /// <param name="text">Texto.</param>
    /// <param name="community">Comunidad resultante.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool TryParseCommunityCode(ReadOnlySpan<char> text, out AutonomousCommunity community)
    {
        text = text.Trim();
        if (text.StartsWith("ES-", StringComparison.OrdinalIgnoreCase))
        {
            text = text[3..];
        }

        foreach (CommunityInfo c in Communities)
        {
            if (text.Equals(c.IsoCode, StringComparison.OrdinalIgnoreCase))
            {
                community = c.Community;
                return true;
            }
        }

        community = default;
        return false;
    }

    /// <summary>
    /// Resuelve un nombre libre de provincia o ciudad principal (p. ej. «Gerona», «Bilbao», «Las Palmas de Gran Canaria»).
    /// </summary>
    /// <param name="name">Nombre en cualquier lengua de España o en inglés.</param>
    /// <param name="province">Provincia resultante.</param>
    /// <returns><c>true</c> si se reconoce.</returns>
    public static bool TryResolveProvince(ReadOnlySpan<char> name, out Province province)
    {
        Span<char> buffer = stackalloc char[TextNormalizer.MaxQueryLength];
        ReadOnlySpan<char> key = buffer[..TextNormalizer.Normalize(Truncate(name), buffer)];
        foreach (ProvinceInfo p in Provinces)
        {
            foreach (string alias in p.Aliases)
            {
                if (key.SequenceEqual(alias))
                {
                    province = p.Province;
                    return true;
                }
            }
        }

        province = default;
        return false;
    }

    /// <summary>
    /// Resuelve un nombre libre de comunidad («Catalonia», «Euskadi», «Comunidad Valenciana»…). Si el texto es
    /// el nombre de una provincia uniprovincial o capital reconocida, devuelve su comunidad.
    /// </summary>
    /// <param name="name">Nombre.</param>
    /// <param name="community">Comunidad resultante.</param>
    /// <returns><c>true</c> si se reconoce.</returns>
    public static bool TryResolveCommunity(ReadOnlySpan<char> name, out AutonomousCommunity community)
    {
        Span<char> buffer = stackalloc char[TextNormalizer.MaxQueryLength];
        ReadOnlySpan<char> key = buffer[..TextNormalizer.Normalize(Truncate(name), buffer)];
        foreach (CommunityInfo c in Communities)
        {
            foreach (string alias in c.Aliases)
            {
                if (key.SequenceEqual(alias))
                {
                    community = c.Community;
                    return true;
                }
            }
        }

        if (TryResolveProvince(name, out Province province))
        {
            community = GetCommunity(province);
            return true;
        }

        community = default;
        return false;
    }

    /// <summary>
    /// Indica si unas coordenadas caen en territorio español (Península, Baleares, Canarias, Ceuta o Melilla).
    /// </summary>
    /// <param name="latitude">Latitud WGS84.</param>
    /// <param name="longitude">Longitud WGS84.</param>
    /// <returns><c>true</c> si está dentro de alguna zona.</returns>
    /// <remarks>
    /// Se usan cajas envolventes: la peninsular incluye también Portugal, Andorra y Gibraltar. Es suficiente para
    /// descartar datos corruptos de APIs externas, no para geocodificación precisa.
    /// </remarks>
    public static bool IsWithinSpain(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude))
        {
            return false;
        }

        foreach (GeoBox box in SpainBoxes)
        {
            if (box.Contains(latitude, longitude))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Valida que una frecuencia terrestre sea coherente con la banda y con la rejilla española.
    /// </summary>
    /// <param name="band">Banda.</param>
    /// <param name="frequency">Frecuencia.</param>
    /// <returns><c>true</c> si es válida.</returns>
    /// <remarks>En FM se aceptan canalizaciones de 50 kHz (existen emisoras en x,x5 MHz); en OM se exige la rejilla de 9 kHz.</remarks>
    public static bool IsValidBroadcastFrequency(RadioBand band, Frequency frequency)
    {
        FrequencyBand definition = FrequencyBand.For(band);
        if (!definition.Contains(frequency))
        {
            return false;
        }

        return band == RadioBand.FM
            ? (frequency.Hertz - definition.Minimum.Hertz) % 50_000 == 0
            : definition.IsOnRaster(frequency);
    }

    private static ReadOnlySpan<char> Truncate(ReadOnlySpan<char> text) =>
        text.Length > TextNormalizer.MaxQueryLength ? text[..TextNormalizer.MaxQueryLength] : text;

    private static ProvinceInfo GetProvinceInfo(Province province)
    {
        int index = (int)province - 1;
        if ((uint)index >= (uint)Provinces.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(province), province, "Código de provincia INE no válido.");
        }

        return Provinces[index];
    }

    private static CommunityInfo GetCommunityInfo(AutonomousCommunity community)
    {
        int index = (int)community;
        if ((uint)index >= (uint)Communities.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(community), community, "Comunidad autónoma no válida.");
        }

        return Communities[index];
    }

    private sealed record CommunityInfo(AutonomousCommunity Community, string IsoCode, string DisplayName, string[] Aliases);

    private sealed record ProvinceInfo(Province Province, AutonomousCommunity Community, string DisplayName, string[] Aliases);

    private readonly record struct GeoBox(string Name, double MinLat, double MaxLat, double MinLon, double MaxLon)
    {
        public bool Contains(double lat, double lon) => lat >= MinLat && lat <= MaxLat && lon >= MinLon && lon <= MaxLon;
    }
}
