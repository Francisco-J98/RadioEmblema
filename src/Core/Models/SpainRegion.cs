namespace RadioEmblema.Core.Models;

/// <summary>
/// Comunidades y ciudades autónomas de España. El valor numérico es un índice compacto (0–18)
/// usado como bit en <see cref="CommunitySet"/>; el código ISO 3166-2:ES se obtiene con
/// <see cref="Utilities.GeoSpainValidator.GetIsoCode"/>.
/// </summary>
public enum AutonomousCommunity : byte
{
    /// <summary>Andalucía (ES-AN).</summary>
    Andalucia = 0,

    /// <summary>Aragón (ES-AR).</summary>
    Aragon = 1,

    /// <summary>Principado de Asturias (ES-AS).</summary>
    Asturias = 2,

    /// <summary>Illes Balears (ES-IB).</summary>
    IllesBalears = 3,

    /// <summary>Canarias (ES-CN).</summary>
    Canarias = 4,

    /// <summary>Cantabria (ES-CB).</summary>
    Cantabria = 5,

    /// <summary>Castilla y León (ES-CL).</summary>
    CastillaYLeon = 6,

    /// <summary>Castilla-La Mancha (ES-CM).</summary>
    CastillaLaMancha = 7,

    /// <summary>Cataluña (ES-CT).</summary>
    Cataluna = 8,

    /// <summary>Extremadura (ES-EX).</summary>
    Extremadura = 9,

    /// <summary>Galicia (ES-GA).</summary>
    Galicia = 10,

    /// <summary>Comunidad de Madrid (ES-MD).</summary>
    Madrid = 11,

    /// <summary>Región de Murcia (ES-MC).</summary>
    Murcia = 12,

    /// <summary>Comunidad Foral de Navarra (ES-NC).</summary>
    Navarra = 13,

    /// <summary>País Vasco / Euskadi (ES-PV).</summary>
    PaisVasco = 14,

    /// <summary>La Rioja (ES-RI).</summary>
    LaRioja = 15,

    /// <summary>Comunitat Valenciana (ES-VC).</summary>
    ComunitatValenciana = 16,

    /// <summary>Ciudad Autónoma de Ceuta (ES-CE).</summary>
    Ceuta = 17,

    /// <summary>Ciudad Autónoma de Melilla (ES-ML).</summary>
    Melilla = 18,
}

/// <summary>
/// Provincias españolas con su código oficial del INE como valor (01–52).
/// El valor también sirve de índice de bit (valor − 1) en <see cref="ProvinceSet"/>.
/// </summary>
public enum Province : byte
{
    /// <summary>Araba/Álava.</summary>
    Alava = 1,

    /// <summary>Albacete.</summary>
    Albacete = 2,

    /// <summary>Alicante/Alacant.</summary>
    Alicante = 3,

    /// <summary>Almería.</summary>
    Almeria = 4,

    /// <summary>Ávila.</summary>
    Avila = 5,

    /// <summary>Badajoz.</summary>
    Badajoz = 6,

    /// <summary>Illes Balears.</summary>
    IllesBalears = 7,

    /// <summary>Barcelona.</summary>
    Barcelona = 8,

    /// <summary>Burgos.</summary>
    Burgos = 9,

    /// <summary>Cáceres.</summary>
    Caceres = 10,

    /// <summary>Cádiz.</summary>
    Cadiz = 11,

    /// <summary>Castellón/Castelló.</summary>
    Castellon = 12,

    /// <summary>Ciudad Real.</summary>
    CiudadReal = 13,

    /// <summary>Córdoba.</summary>
    Cordoba = 14,

    /// <summary>A Coruña.</summary>
    ACoruna = 15,

    /// <summary>Cuenca.</summary>
    Cuenca = 16,

    /// <summary>Girona.</summary>
    Girona = 17,

    /// <summary>Granada.</summary>
    Granada = 18,

    /// <summary>Guadalajara.</summary>
    Guadalajara = 19,

    /// <summary>Gipuzkoa.</summary>
    Gipuzkoa = 20,

    /// <summary>Huelva.</summary>
    Huelva = 21,

    /// <summary>Huesca.</summary>
    Huesca = 22,

    /// <summary>Jaén.</summary>
    Jaen = 23,

    /// <summary>León.</summary>
    Leon = 24,

    /// <summary>Lleida.</summary>
    Lleida = 25,

    /// <summary>La Rioja.</summary>
    LaRioja = 26,

    /// <summary>Lugo.</summary>
    Lugo = 27,

    /// <summary>Madrid.</summary>
    Madrid = 28,

    /// <summary>Málaga.</summary>
    Malaga = 29,

    /// <summary>Murcia.</summary>
    Murcia = 30,

    /// <summary>Navarra.</summary>
    Navarra = 31,

    /// <summary>Ourense.</summary>
    Ourense = 32,

    /// <summary>Asturias.</summary>
    Asturias = 33,

    /// <summary>Palencia.</summary>
    Palencia = 34,

    /// <summary>Las Palmas.</summary>
    LasPalmas = 35,

    /// <summary>Pontevedra.</summary>
    Pontevedra = 36,

    /// <summary>Salamanca.</summary>
    Salamanca = 37,

    /// <summary>Santa Cruz de Tenerife.</summary>
    SantaCruzDeTenerife = 38,

    /// <summary>Cantabria.</summary>
    Cantabria = 39,

    /// <summary>Segovia.</summary>
    Segovia = 40,

    /// <summary>Sevilla.</summary>
    Sevilla = 41,

    /// <summary>Soria.</summary>
    Soria = 42,

    /// <summary>Tarragona.</summary>
    Tarragona = 43,

    /// <summary>Teruel.</summary>
    Teruel = 44,

    /// <summary>Toledo.</summary>
    Toledo = 45,

    /// <summary>Valencia/València.</summary>
    Valencia = 46,

    /// <summary>Valladolid.</summary>
    Valladolid = 47,

    /// <summary>Bizkaia.</summary>
    Bizkaia = 48,

    /// <summary>Zamora.</summary>
    Zamora = 49,

    /// <summary>Zaragoza.</summary>
    Zaragoza = 50,

    /// <summary>Ceuta.</summary>
    Ceuta = 51,

    /// <summary>Melilla.</summary>
    Melilla = 52,
}

/// <summary>Ámbito geográfico de emisión de una emisora.</summary>
public enum CoverageScope : byte
{
    /// <summary>Cobertura en todo el territorio nacional.</summary>
    Nacional = 0,

    /// <summary>Cobertura de una o varias comunidades autónomas completas.</summary>
    Autonomico = 1,

    /// <summary>Cobertura de una o varias provincias.</summary>
    Provincial = 2,

    /// <summary>Emisora municipal o comarcal.</summary>
    Local = 3,
}
