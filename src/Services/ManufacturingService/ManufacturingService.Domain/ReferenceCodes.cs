namespace His.Hope.ManufacturingService.Domain;

/// <summary>A code from an international code list with its English name.</summary>
public sealed record ReferenceCode(string Code, string Name);

/// <summary>
/// Static international code lists used to validate master data on write: UN/ECE Recommendation 20
/// unit codes (a curated subset of the common codes), ISO 3166-1 alpha-2 countries and ISO 4217
/// currencies. Existing rows are not re-validated; only creates and updates are checked.
/// </summary>
public static class ReferenceCodes
{
    /// <summary>UN/ECE Recommendation 20 common codes for the units this factory uses.</summary>
    public static readonly IReadOnlyList<ReferenceCode> UneceUnits =
    [
        new("KGM", "kilogram"), new("GRM", "gram"), new("MGM", "milligram"), new("TNE", "tonne (metric ton)"),
        new("LTR", "litre"), new("MLT", "millilitre"), new("MTR", "metre"), new("CMT", "centimetre"), new("MMT", "millimetre"),
        new("MTK", "square metre"), new("MTQ", "cubic metre"), new("H87", "piece"), new("C62", "one (unit)"), new("EA", "each"),
        new("BX", "box"), new("CT", "carton"), new("BG", "bag"), new("BO", "bottle"), new("PK", "pack"), new("CS", "case"),
        new("PR", "pair"), new("SET", "set"), new("DZN", "dozen"), new("PL", "pail"), new("CA", "can"), new("RO", "roll"),
        new("SA", "sack"), new("TU", "tube"), new("DR", "drum"), new("CR", "crate"), new("NPL", "number of parcels"), new("PA", "packet"),
        new("HUR", "hour"), new("MIN", "minute"), new("SEC", "second"), new("DAY", "day"), new("WEE", "week"), new("MON", "month"),
        new("CEL", "degree Celsius"), new("KWH", "kilowatt hour"), new("P1", "percent"),
    ];

    /// <summary>ISO 3166-1 alpha-2 country codes (officially assigned).</summary>
    public static readonly IReadOnlyList<ReferenceCode> Countries =
    [
        new("AD", "Andorra"), new("AE", "United Arab Emirates"), new("AF", "Afghanistan"), new("AG", "Antigua and Barbuda"),
        new("AI", "Anguilla"), new("AL", "Albania"), new("AM", "Armenia"), new("AO", "Angola"), new("AQ", "Antarctica"),
        new("AR", "Argentina"), new("AS", "American Samoa"), new("AT", "Austria"), new("AU", "Australia"), new("AW", "Aruba"),
        new("AX", "Åland Islands"), new("AZ", "Azerbaijan"), new("BA", "Bosnia and Herzegovina"), new("BB", "Barbados"),
        new("BD", "Bangladesh"), new("BE", "Belgium"), new("BF", "Burkina Faso"), new("BG", "Bulgaria"), new("BH", "Bahrain"),
        new("BI", "Burundi"), new("BJ", "Benin"), new("BL", "Saint Barthélemy"), new("BM", "Bermuda"), new("BN", "Brunei Darussalam"),
        new("BO", "Bolivia"), new("BQ", "Bonaire, Sint Eustatius and Saba"), new("BR", "Brazil"), new("BS", "Bahamas"),
        new("BT", "Bhutan"), new("BV", "Bouvet Island"), new("BW", "Botswana"), new("BY", "Belarus"), new("BZ", "Belize"),
        new("CA", "Canada"), new("CC", "Cocos (Keeling) Islands"), new("CD", "Congo (Democratic Republic)"),
        new("CF", "Central African Republic"), new("CG", "Congo"), new("CH", "Switzerland"), new("CI", "Côte d'Ivoire"),
        new("CK", "Cook Islands"), new("CL", "Chile"), new("CM", "Cameroon"), new("CN", "China"), new("CO", "Colombia"),
        new("CR", "Costa Rica"), new("CU", "Cuba"), new("CV", "Cabo Verde"), new("CW", "Curaçao"), new("CX", "Christmas Island"),
        new("CY", "Cyprus"), new("CZ", "Czechia"), new("DE", "Germany"), new("DJ", "Djibouti"), new("DK", "Denmark"),
        new("DM", "Dominica"), new("DO", "Dominican Republic"), new("DZ", "Algeria"), new("EC", "Ecuador"), new("EE", "Estonia"),
        new("EG", "Egypt"), new("EH", "Western Sahara"), new("ER", "Eritrea"), new("ES", "Spain"), new("ET", "Ethiopia"),
        new("FI", "Finland"), new("FJ", "Fiji"), new("FK", "Falkland Islands (Malvinas)"), new("FM", "Micronesia"),
        new("FO", "Faroe Islands"), new("FR", "France"), new("GA", "Gabon"), new("GB", "United Kingdom"), new("GD", "Grenada"),
        new("GE", "Georgia"), new("GF", "French Guiana"), new("GG", "Guernsey"), new("GH", "Ghana"), new("GI", "Gibraltar"),
        new("GL", "Greenland"), new("GM", "Gambia"), new("GN", "Guinea"), new("GP", "Guadeloupe"), new("GQ", "Equatorial Guinea"),
        new("GR", "Greece"), new("GS", "South Georgia and the South Sandwich Islands"), new("GT", "Guatemala"), new("GU", "Guam"),
        new("GW", "Guinea-Bissau"), new("GY", "Guyana"), new("HK", "Hong Kong"), new("HM", "Heard Island and McDonald Islands"),
        new("HN", "Honduras"), new("HR", "Croatia"), new("HT", "Haiti"), new("HU", "Hungary"), new("ID", "Indonesia"),
        new("IE", "Ireland"), new("IL", "Israel"), new("IM", "Isle of Man"), new("IN", "India"),
        new("IO", "British Indian Ocean Territory"), new("IQ", "Iraq"), new("IR", "Iran"), new("IS", "Iceland"), new("IT", "Italy"),
        new("JE", "Jersey"), new("JM", "Jamaica"), new("JO", "Jordan"), new("JP", "Japan"), new("KE", "Kenya"),
        new("KG", "Kyrgyzstan"), new("KH", "Cambodia"), new("KI", "Kiribati"), new("KM", "Comoros"),
        new("KN", "Saint Kitts and Nevis"), new("KP", "Korea (Democratic People's Republic)"), new("KR", "Korea (Republic)"),
        new("KW", "Kuwait"), new("KY", "Cayman Islands"), new("KZ", "Kazakhstan"), new("LA", "Lao People's Democratic Republic"),
        new("LB", "Lebanon"), new("LC", "Saint Lucia"), new("LI", "Liechtenstein"), new("LK", "Sri Lanka"), new("LR", "Liberia"),
        new("LS", "Lesotho"), new("LT", "Lithuania"), new("LU", "Luxembourg"), new("LV", "Latvia"), new("LY", "Libya"),
        new("MA", "Morocco"), new("MC", "Monaco"), new("MD", "Moldova"), new("ME", "Montenegro"),
        new("MF", "Saint Martin (French part)"), new("MG", "Madagascar"), new("MH", "Marshall Islands"),
        new("MK", "North Macedonia"), new("ML", "Mali"), new("MM", "Myanmar"), new("MN", "Mongolia"), new("MO", "Macao"),
        new("MP", "Northern Mariana Islands"), new("MQ", "Martinique"), new("MR", "Mauritania"), new("MS", "Montserrat"),
        new("MT", "Malta"), new("MU", "Mauritius"), new("MV", "Maldives"), new("MW", "Malawi"), new("MX", "Mexico"),
        new("MY", "Malaysia"), new("MZ", "Mozambique"), new("NA", "Namibia"), new("NC", "New Caledonia"), new("NE", "Niger"),
        new("NF", "Norfolk Island"), new("NG", "Nigeria"), new("NI", "Nicaragua"), new("NL", "Netherlands"), new("NO", "Norway"),
        new("NP", "Nepal"), new("NR", "Nauru"), new("NU", "Niue"), new("NZ", "New Zealand"), new("OM", "Oman"),
        new("PA", "Panama"), new("PE", "Peru"), new("PF", "French Polynesia"), new("PG", "Papua New Guinea"),
        new("PH", "Philippines"), new("PK", "Pakistan"), new("PL", "Poland"), new("PM", "Saint Pierre and Miquelon"),
        new("PN", "Pitcairn"), new("PR", "Puerto Rico"), new("PS", "Palestine, State of"), new("PT", "Portugal"), new("PW", "Palau"),
        new("PY", "Paraguay"), new("QA", "Qatar"), new("RE", "Réunion"), new("RO", "Romania"), new("RS", "Serbia"),
        new("RU", "Russian Federation"), new("RW", "Rwanda"), new("SA", "Saudi Arabia"), new("SB", "Solomon Islands"),
        new("SC", "Seychelles"), new("SD", "Sudan"), new("SE", "Sweden"), new("SG", "Singapore"),
        new("SH", "Saint Helena, Ascension and Tristan da Cunha"), new("SI", "Slovenia"), new("SJ", "Svalbard and Jan Mayen"),
        new("SK", "Slovakia"), new("SL", "Sierra Leone"), new("SM", "San Marino"), new("SN", "Senegal"), new("SO", "Somalia"),
        new("SR", "Suriname"), new("SS", "South Sudan"), new("ST", "Sao Tome and Principe"), new("SV", "El Salvador"),
        new("SX", "Sint Maarten (Dutch part)"), new("SY", "Syrian Arab Republic"), new("SZ", "Eswatini"),
        new("TC", "Turks and Caicos Islands"), new("TD", "Chad"), new("TF", "French Southern Territories"), new("TG", "Togo"),
        new("TH", "Thailand"), new("TJ", "Tajikistan"), new("TK", "Tokelau"), new("TL", "Timor-Leste"), new("TM", "Turkmenistan"),
        new("TN", "Tunisia"), new("TO", "Tonga"), new("TR", "Türkiye"), new("TT", "Trinidad and Tobago"), new("TV", "Tuvalu"),
        new("TW", "Taiwan"), new("TZ", "Tanzania"), new("UA", "Ukraine"), new("UG", "Uganda"),
        new("UM", "United States Minor Outlying Islands"), new("US", "United States of America"), new("UY", "Uruguay"),
        new("UZ", "Uzbekistan"), new("VA", "Holy See"), new("VC", "Saint Vincent and the Grenadines"), new("VE", "Venezuela"),
        new("VG", "Virgin Islands (British)"), new("VI", "Virgin Islands (U.S.)"), new("VN", "Viet Nam"), new("VU", "Vanuatu"),
        new("WF", "Wallis and Futuna"), new("WS", "Samoa"), new("YE", "Yemen"), new("YT", "Mayotte"), new("ZA", "South Africa"),
        new("ZM", "Zambia"), new("ZW", "Zimbabwe"),
    ];

    /// <summary>ISO 4217 active currency codes.</summary>
    public static readonly IReadOnlyList<ReferenceCode> Currencies =
    [
        new("AED", "UAE dirham"), new("AFN", "Afghani"), new("ALL", "Lek"), new("AMD", "Armenian dram"),
        new("ANG", "Netherlands Antillean guilder"), new("AOA", "Kwanza"), new("ARS", "Argentine peso"), new("AUD", "Australian dollar"),
        new("AWG", "Aruban florin"), new("AZN", "Azerbaijan manat"), new("BAM", "Convertible mark"), new("BBD", "Barbados dollar"),
        new("BDT", "Taka"), new("BGN", "Bulgarian lev"), new("BHD", "Bahraini dinar"), new("BIF", "Burundi franc"),
        new("BMD", "Bermudian dollar"), new("BND", "Brunei dollar"), new("BOB", "Boliviano"), new("BRL", "Brazilian real"),
        new("BSD", "Bahamian dollar"), new("BTN", "Ngultrum"), new("BWP", "Pula"), new("BYN", "Belarusian ruble"),
        new("BZD", "Belize dollar"), new("CAD", "Canadian dollar"), new("CDF", "Congolese franc"), new("CHF", "Swiss franc"),
        new("CLP", "Chilean peso"), new("CNY", "Yuan renminbi"), new("COP", "Colombian peso"), new("CRC", "Costa Rican colon"),
        new("CUP", "Cuban peso"), new("CVE", "Cabo Verde escudo"), new("CZK", "Czech koruna"), new("DJF", "Djibouti franc"),
        new("DKK", "Danish krone"), new("DOP", "Dominican peso"), new("DZD", "Algerian dinar"), new("EGP", "Egyptian pound"),
        new("ERN", "Nakfa"), new("ETB", "Ethiopian birr"), new("EUR", "Euro"), new("FJD", "Fiji dollar"),
        new("FKP", "Falkland Islands pound"), new("GBP", "Pound sterling"), new("GEL", "Lari"), new("GHS", "Ghana cedi"),
        new("GIP", "Gibraltar pound"), new("GMD", "Dalasi"), new("GNF", "Guinean franc"), new("GTQ", "Quetzal"),
        new("GYD", "Guyana dollar"), new("HKD", "Hong Kong dollar"), new("HNL", "Lempira"), new("HTG", "Gourde"),
        new("HUF", "Forint"), new("IDR", "Rupiah"), new("ILS", "New Israeli sheqel"), new("INR", "Indian rupee"),
        new("IQD", "Iraqi dinar"), new("IRR", "Iranian rial"), new("ISK", "Iceland krona"), new("JMD", "Jamaican dollar"),
        new("JOD", "Jordanian dinar"), new("JPY", "Yen"), new("KES", "Kenyan shilling"), new("KGS", "Som"), new("KHR", "Riel"),
        new("KMF", "Comorian franc"), new("KPW", "North Korean won"), new("KRW", "Won"), new("KWD", "Kuwaiti dinar"),
        new("KYD", "Cayman Islands dollar"), new("KZT", "Tenge"), new("LAK", "Lao kip"), new("LBP", "Lebanese pound"),
        new("LKR", "Sri Lanka rupee"), new("LRD", "Liberian dollar"), new("LSL", "Loti"), new("LYD", "Libyan dinar"),
        new("MAD", "Moroccan dirham"), new("MDL", "Moldovan leu"), new("MGA", "Malagasy ariary"), new("MKD", "Denar"),
        new("MMK", "Kyat"), new("MNT", "Tugrik"), new("MOP", "Pataca"), new("MRU", "Ouguiya"), new("MUR", "Mauritius rupee"),
        new("MVR", "Rufiyaa"), new("MWK", "Malawi kwacha"), new("MXN", "Mexican peso"), new("MYR", "Malaysian ringgit"),
        new("MZN", "Mozambique metical"), new("NAD", "Namibia dollar"), new("NGN", "Naira"), new("NIO", "Cordoba oro"),
        new("NOK", "Norwegian krone"), new("NPR", "Nepalese rupee"), new("NZD", "New Zealand dollar"), new("OMR", "Rial Omani"),
        new("PAB", "Balboa"), new("PEN", "Sol"), new("PGK", "Kina"), new("PHP", "Philippine peso"), new("PKR", "Pakistan rupee"),
        new("PLN", "Zloty"), new("PYG", "Guarani"), new("QAR", "Qatari rial"), new("RON", "Romanian leu"),
        new("RSD", "Serbian dinar"), new("RUB", "Russian ruble"), new("RWF", "Rwanda franc"), new("SAR", "Saudi riyal"),
        new("SBD", "Solomon Islands dollar"), new("SCR", "Seychelles rupee"), new("SDG", "Sudanese pound"),
        new("SEK", "Swedish krona"), new("SGD", "Singapore dollar"), new("SHP", "Saint Helena pound"), new("SLE", "Leone"),
        new("SOS", "Somali shilling"), new("SRD", "Surinam dollar"), new("SSP", "South Sudanese pound"), new("STN", "Dobra"),
        new("SVC", "El Salvador colon"), new("SYP", "Syrian pound"), new("SZL", "Lilangeni"), new("THB", "Baht"),
        new("TJS", "Somoni"), new("TMT", "Turkmenistan new manat"), new("TND", "Tunisian dinar"), new("TOP", "Pa'anga"),
        new("TRY", "Turkish lira"), new("TTD", "Trinidad and Tobago dollar"), new("TWD", "New Taiwan dollar"),
        new("TZS", "Tanzanian shilling"), new("UAH", "Hryvnia"), new("UGX", "Uganda shilling"), new("USD", "US dollar"),
        new("UYU", "Peso uruguayo"), new("UZS", "Uzbekistan sum"), new("VES", "Bolívar soberano"), new("VND", "Dong"),
        new("VUV", "Vatu"), new("WST", "Tala"), new("XAF", "CFA franc BEAC"), new("XCD", "East Caribbean dollar"),
        new("XOF", "CFA franc BCEAO"), new("XPF", "CFP franc"), new("YER", "Yemeni rial"), new("ZAR", "Rand"),
        new("ZMW", "Zambian kwacha"), new("ZWG", "Zimbabwe gold"),
    ];

    private static readonly HashSet<string> UneceUnitSet = UneceUnits.Select(x => x.Code).ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> CountrySet = Countries.Select(x => x.Code).ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> CurrencySet = Currencies.Select(x => x.Code).ToHashSet(StringComparer.Ordinal);

    /// <summary>True for a UN/ECE Rec 20 code in <see cref="UneceUnits"/> (case-sensitive, upper case).</summary>
    public static bool IsUneceUnit(string? code) => code is not null && UneceUnitSet.Contains(code);

    /// <summary>True for an ISO 3166-1 alpha-2 code (case-sensitive, upper case).</summary>
    public static bool IsCountry(string? code) => code is not null && CountrySet.Contains(code);

    /// <summary>True for an ISO 4217 currency code (case-sensitive, upper case).</summary>
    public static bool IsCurrency(string? code) => code is not null && CurrencySet.Contains(code);

    /// <summary>
    /// The UN/ECE code for an internal unit code (<c>kg</c>, <c>pcs</c>, …), as the migration backfills it;
    /// null when the internal code has no known equivalent.
    /// </summary>
    public static string? UneceCodeForInternalUom(string? internalCode) =>
        internalCode is null ? null : InternalUomToUnece.GetValueOrDefault(internalCode.Trim().ToLowerInvariant());

    /// <summary>Internal unit codes with a known UN/ECE Rec 20 equivalent (keys lower case).</summary>
    public static readonly IReadOnlyDictionary<string, string> InternalUomToUnece = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["kg"] = "KGM", ["g"] = "GRM", ["mg"] = "MGM", ["t"] = "TNE", ["tonne"] = "TNE",
        ["l"] = "LTR", ["ml"] = "MLT", ["m"] = "MTR", ["cm"] = "CMT", ["mm"] = "MMT", ["m2"] = "MTK", ["m3"] = "MTQ",
        ["pcs"] = "H87", ["ea"] = "H87", ["piece"] = "H87", ["cai"] = "H87",
        ["box"] = "BX", ["hop"] = "BX", ["carton"] = "CT", ["thung"] = "CT", ["bag"] = "BG", ["bao"] = "BG",
        ["bottle"] = "BO", ["chai"] = "BO", ["pack"] = "PK", ["goi"] = "PK",
        ["h"] = "HUR", ["min"] = "MIN", ["s"] = "SEC",
    };
}
