using System;
using System.Collections.Generic;
using System.Linq;

namespace TelegramClient.UWP.Models
{
    public class Country
    {
        public string Code { get; set; }
        public string PhoneCode { get; set; }
        public string Name { get; set; }

        public string DisplayName
        {
            get { return string.Format("{0}  +{1}", Name, PhoneCode); }
        }

        public string PhoneCodeDisplay
        {
            get { return "+" + PhoneCode; }
        }

        private static List<Country> _all;

        public static IReadOnlyList<Country> All
        {
            get
            {
                if (_all == null)
                {
                    _all = BuildList();
                }
                return _all;
            }
        }

        public static Country FindByIso(string iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return null;
            return All.FirstOrDefault(c => string.Equals(c.Code, iso.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public static Country FindByPhoneCode(string phoneCode)
        {
            if (string.IsNullOrWhiteSpace(phoneCode)) return null;
            var clean = phoneCode.Trim().TrimStart('+');
            if (clean == "1") return FindByIso("US");
            if (clean == "7") return FindByIso("RU");
            return All.FirstOrDefault(c => string.Equals(c.PhoneCode, clean, StringComparison.OrdinalIgnoreCase));
        }

        public static Country GetDefaultForLanguage(string langTag, string detectedIso = null)
        {
            string effective = langTag;
            if (string.IsNullOrWhiteSpace(effective))
            {
                try { effective = Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride; } catch { }
            }
            if (string.IsNullOrWhiteSpace(effective))
            {
                try { effective = Windows.Globalization.ApplicationLanguages.Languages.FirstOrDefault(); } catch { }
            }
            if (string.IsNullOrWhiteSpace(effective))
            {
                try { effective = System.Globalization.CultureInfo.CurrentUICulture.Name; } catch { }
            }

            string iso = MapLanguageToCountryIso(effective);
            if (!string.IsNullOrEmpty(iso))
            {
                var byLang = FindByIso(iso);
                if (byLang != null) return byLang;
            }

            var detected = FindByIso(detectedIso);
            if (detected != null) return detected;

            try
            {
                var geo = new Windows.Globalization.GeographicRegion();
                var byGeo = FindByIso(geo.CodeTwoLetter);
                if (byGeo != null) return byGeo;
            }
            catch { }

            return FindByIso("US") ?? All[0];
        }

        private static string MapLanguageToCountryIso(string lang)
        {
            if (string.IsNullOrWhiteSpace(lang)) return null;
            string l = lang.Trim().Replace('_', '-').ToLowerInvariant();

            if (l.StartsWith("en-gb")) return "GB";
            if (l.StartsWith("en-ca")) return "CA";
            if (l.StartsWith("en-au")) return "AU";
            if (l.StartsWith("en-nz")) return "NZ";
            if (l.StartsWith("en-ie")) return "IE";
            if (l == "en" || l.StartsWith("en-")) return "US";

            if (l == "ru" || l.StartsWith("ru-")) return "RU";
            if (l == "uk" || l.StartsWith("uk-")) return "UA";
            if (l == "be" || l.StartsWith("be-")) return "BY";
            if (l == "kk" || l.StartsWith("kk-")) return "KZ";

            if (l.StartsWith("de-at")) return "AT";
            if (l.StartsWith("de-ch")) return "CH";
            if (l == "de" || l.StartsWith("de-")) return "DE";

            if (l.StartsWith("es-mx")) return "MX";
            if (l.StartsWith("es-ar")) return "AR";
            if (l.StartsWith("es-co")) return "CO";
            if (l == "es" || l.StartsWith("es-")) return "ES";

            if (l.StartsWith("fr-ca")) return "CA";
            if (l.StartsWith("fr-be")) return "BE";
            if (l.StartsWith("fr-ch")) return "CH";
            if (l == "fr" || l.StartsWith("fr-")) return "FR";

            if (l == "it" || l.StartsWith("it-")) return "IT";
            if (l.StartsWith("nl-be")) return "BE";
            if (l == "nl" || l.StartsWith("nl-")) return "NL";
            if (l == "pl" || l.StartsWith("pl-")) return "PL";

            if (l.StartsWith("pt-br")) return "BR";
            if (l == "pt" || l.StartsWith("pt-")) return "PT";
            if (l == "tr" || l.StartsWith("tr-")) return "TR";
            if (l == "cs" || l.StartsWith("cs-")) return "CZ";

            if (l.StartsWith("ar-eg")) return "EG";
            if (l.StartsWith("ar-ae")) return "AE";
            if (l == "ar" || l.StartsWith("ar-")) return "SA";

            if (l.StartsWith("zh-tw") || l.StartsWith("zh-hant")) return "TW";
            if (l.StartsWith("zh-hk")) return "HK";
            if (l.StartsWith("zh-mo")) return "MO";
            if (l == "zh" || l.StartsWith("zh-")) return "CN";

            if (l == "ja" || l.StartsWith("ja-")) return "JP";
            if (l == "ko" || l.StartsWith("ko-")) return "KR";
            if (l == "hi" || l.StartsWith("hi-")) return "IN";
            if (l == "id" || l.StartsWith("id-")) return "ID";
            if (l == "vi" || l.StartsWith("vi-")) return "VN";
            if (l == "ro" || l.StartsWith("ro-")) return "RO";
            if (l == "hu" || l.StartsWith("hu-")) return "HU";
            if (l == "el" || l.StartsWith("el-")) return "GR";

            return null;
        }

        private static List<Country> BuildList()
        {
            return new List<Country>
            {
                new Country { Code = "AF", PhoneCode = "93", Name = "Afghanistan" },
                new Country { Code = "AL", PhoneCode = "355", Name = "Albania" },
                new Country { Code = "DZ", PhoneCode = "213", Name = "Algeria" },
                new Country { Code = "AD", PhoneCode = "376", Name = "Andorra" },
                new Country { Code = "AO", PhoneCode = "244", Name = "Angola" },
                new Country { Code = "AR", PhoneCode = "54", Name = "Argentina" },
                new Country { Code = "AM", PhoneCode = "374", Name = "Armenia" },
                new Country { Code = "AU", PhoneCode = "61", Name = "Australia" },
                new Country { Code = "AT", PhoneCode = "43", Name = "Austria" },
                new Country { Code = "AZ", PhoneCode = "994", Name = "Azerbaijan" },
                new Country { Code = "BH", PhoneCode = "973", Name = "Bahrain" },
                new Country { Code = "BD", PhoneCode = "880", Name = "Bangladesh" },
                new Country { Code = "BY", PhoneCode = "375", Name = "Belarus" },
                new Country { Code = "BE", PhoneCode = "32", Name = "Belgium" },
                new Country { Code = "BO", PhoneCode = "591", Name = "Bolivia" },
                new Country { Code = "BA", PhoneCode = "387", Name = "Bosnia & Herzegovina" },
                new Country { Code = "BR", PhoneCode = "55", Name = "Brazil" },
                new Country { Code = "BG", PhoneCode = "359", Name = "Bulgaria" },
                new Country { Code = "KH", PhoneCode = "855", Name = "Cambodia" },
                new Country { Code = "CM", PhoneCode = "237", Name = "Cameroon" },
                new Country { Code = "CA", PhoneCode = "1", Name = "Canada" },
                new Country { Code = "CL", PhoneCode = "56", Name = "Chile" },
                new Country { Code = "CN", PhoneCode = "86", Name = "China" },
                new Country { Code = "CO", PhoneCode = "57", Name = "Colombia" },
                new Country { Code = "CR", PhoneCode = "506", Name = "Costa Rica" },
                new Country { Code = "HR", PhoneCode = "385", Name = "Croatia" },
                new Country { Code = "CU", PhoneCode = "53", Name = "Cuba" },
                new Country { Code = "CY", PhoneCode = "357", Name = "Cyprus" },
                new Country { Code = "CZ", PhoneCode = "420", Name = "Czechia" },
                new Country { Code = "DK", PhoneCode = "45", Name = "Denmark" },
                new Country { Code = "DO", PhoneCode = "1", Name = "Dominican Republic" },
                new Country { Code = "EC", PhoneCode = "593", Name = "Ecuador" },
                new Country { Code = "EG", PhoneCode = "20", Name = "Egypt" },
                new Country { Code = "SV", PhoneCode = "503", Name = "El Salvador" },
                new Country { Code = "EE", PhoneCode = "372", Name = "Estonia" },
                new Country { Code = "ET", PhoneCode = "251", Name = "Ethiopia" },
                new Country { Code = "FI", PhoneCode = "358", Name = "Finland" },
                new Country { Code = "FR", PhoneCode = "33", Name = "France" },
                new Country { Code = "GE", PhoneCode = "995", Name = "Georgia" },
                new Country { Code = "DE", PhoneCode = "49", Name = "Germany" },
                new Country { Code = "GH", PhoneCode = "233", Name = "Ghana" },
                new Country { Code = "GR", PhoneCode = "30", Name = "Greece" },
                new Country { Code = "GT", PhoneCode = "502", Name = "Guatemala" },
                new Country { Code = "HN", PhoneCode = "504", Name = "Honduras" },
                new Country { Code = "HK", PhoneCode = "852", Name = "Hong Kong" },
                new Country { Code = "HU", PhoneCode = "36", Name = "Hungary" },
                new Country { Code = "IS", PhoneCode = "354", Name = "Iceland" },
                new Country { Code = "IN", PhoneCode = "91", Name = "India" },
                new Country { Code = "ID", PhoneCode = "62", Name = "Indonesia" },
                new Country { Code = "IR", PhoneCode = "98", Name = "Iran" },
                new Country { Code = "IQ", PhoneCode = "964", Name = "Iraq" },
                new Country { Code = "IE", PhoneCode = "353", Name = "Ireland" },
                new Country { Code = "IL", PhoneCode = "972", Name = "Israel" },
                new Country { Code = "IT", PhoneCode = "39", Name = "Italy" },
                new Country { Code = "JP", PhoneCode = "81", Name = "Japan" },
                new Country { Code = "JO", PhoneCode = "962", Name = "Jordan" },
                new Country { Code = "KZ", PhoneCode = "7", Name = "Kazakhstan" },
                new Country { Code = "KE", PhoneCode = "254", Name = "Kenya" },
                new Country { Code = "KW", PhoneCode = "965", Name = "Kuwait" },
                new Country { Code = "KG", PhoneCode = "996", Name = "Kyrgyzstan" },
                new Country { Code = "LV", PhoneCode = "371", Name = "Latvia" },
                new Country { Code = "LB", PhoneCode = "961", Name = "Lebanon" },
                new Country { Code = "LT", PhoneCode = "370", Name = "Lithuania" },
                new Country { Code = "LU", PhoneCode = "352", Name = "Luxembourg" },
                new Country { Code = "MO", PhoneCode = "853", Name = "Macau" },
                new Country { Code = "MK", PhoneCode = "389", Name = "North Macedonia" },
                new Country { Code = "MY", PhoneCode = "60", Name = "Malaysia" },
                new Country { Code = "MV", PhoneCode = "960", Name = "Maldives" },
                new Country { Code = "MT", PhoneCode = "356", Name = "Malta" },
                new Country { Code = "MX", PhoneCode = "52", Name = "Mexico" },
                new Country { Code = "MD", PhoneCode = "373", Name = "Moldova" },
                new Country { Code = "MN", PhoneCode = "976", Name = "Mongolia" },
                new Country { Code = "ME", PhoneCode = "382", Name = "Montenegro" },
                new Country { Code = "MA", PhoneCode = "212", Name = "Morocco" },
                new Country { Code = "NP", PhoneCode = "977", Name = "Nepal" },
                new Country { Code = "NL", PhoneCode = "31", Name = "Netherlands" },
                new Country { Code = "NZ", PhoneCode = "64", Name = "New Zealand" },
                new Country { Code = "NG", PhoneCode = "234", Name = "Nigeria" },
                new Country { Code = "NO", PhoneCode = "47", Name = "Norway" },
                new Country { Code = "OM", PhoneCode = "968", Name = "Oman" },
                new Country { Code = "PK", PhoneCode = "92", Name = "Pakistan" },
                new Country { Code = "PA", PhoneCode = "507", Name = "Panama" },
                new Country { Code = "PY", PhoneCode = "595", Name = "Paraguay" },
                new Country { Code = "PE", PhoneCode = "51", Name = "Peru" },
                new Country { Code = "PH", PhoneCode = "63", Name = "Philippines" },
                new Country { Code = "PL", PhoneCode = "48", Name = "Poland" },
                new Country { Code = "PT", PhoneCode = "351", Name = "Portugal" },
                new Country { Code = "QA", PhoneCode = "974", Name = "Qatar" },
                new Country { Code = "RO", PhoneCode = "40", Name = "Romania" },
                new Country { Code = "RU", PhoneCode = "7", Name = "Russia" },
                new Country { Code = "SA", PhoneCode = "966", Name = "Saudi Arabia" },
                new Country { Code = "RS", PhoneCode = "381", Name = "Serbia" },
                new Country { Code = "SG", PhoneCode = "65", Name = "Singapore" },
                new Country { Code = "SK", PhoneCode = "421", Name = "Slovakia" },
                new Country { Code = "SI", PhoneCode = "386", Name = "Slovenia" },
                new Country { Code = "ZA", PhoneCode = "27", Name = "South Africa" },
                new Country { Code = "KR", PhoneCode = "82", Name = "South Korea" },
                new Country { Code = "ES", PhoneCode = "34", Name = "Spain" },
                new Country { Code = "LK", PhoneCode = "94", Name = "Sri Lanka" },
                new Country { Code = "SE", PhoneCode = "46", Name = "Sweden" },
                new Country { Code = "CH", PhoneCode = "41", Name = "Switzerland" },
                new Country { Code = "TW", PhoneCode = "886", Name = "Taiwan" },
                new Country { Code = "TJ", PhoneCode = "992", Name = "Tajikistan" },
                new Country { Code = "TH", PhoneCode = "66", Name = "Thailand" },
                new Country { Code = "TN", PhoneCode = "216", Name = "Tunisia" },
                new Country { Code = "TR", PhoneCode = "90", Name = "Turkey" },
                new Country { Code = "TM", PhoneCode = "993", Name = "Turkmenistan" },
                new Country { Code = "UA", PhoneCode = "380", Name = "Ukraine" },
                new Country { Code = "AE", PhoneCode = "971", Name = "United Arab Emirates" },
                new Country { Code = "GB", PhoneCode = "44", Name = "United Kingdom" },
                new Country { Code = "US", PhoneCode = "1", Name = "USA" },
                new Country { Code = "UY", PhoneCode = "598", Name = "Uruguay" },
                new Country { Code = "UZ", PhoneCode = "998", Name = "Uzbekistan" },
                new Country { Code = "VE", PhoneCode = "58", Name = "Venezuela" },
                new Country { Code = "VN", PhoneCode = "84", Name = "Vietnam" }
            };
        }
    }
}
