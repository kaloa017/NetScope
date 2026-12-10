using System.Collections.Generic;
using System.Globalization;

namespace NetScope
{
    /// <summary>Built-in list of capitals and large cities for the "Where is this PC?" picker.</summary>
    static class Cities
    {
        public class City
        {
            public string Name, Country;
            public double Lat, Lon;
            public override string ToString() { return Name + ", " + Country; }
        }

        const string Data =
            "Oslo|Norway|59.913|10.752;Bergen|Norway|60.392|5.324;Trondheim|Norway|63.431|10.395;Stavanger|Norway|58.970|5.733;Tromsø|Norway|69.649|18.956;" +
            "Stockholm|Sweden|59.329|18.069;Gothenburg|Sweden|57.709|11.975;Malmö|Sweden|55.605|13.004;Copenhagen|Denmark|55.676|12.568;Aarhus|Denmark|56.157|10.211;" +
            "Helsinki|Finland|60.170|24.938;Reykjavik|Iceland|64.147|-21.943;Tallinn|Estonia|59.437|24.754;Riga|Latvia|56.950|24.105;Vilnius|Lithuania|54.687|25.280;" +
            "London|United Kingdom|51.507|-0.128;Manchester|United Kingdom|53.481|-2.243;Edinburgh|United Kingdom|55.953|-3.189;Dublin|Ireland|53.350|-6.260;" +
            "Paris|France|48.857|2.352;Lyon|France|45.764|4.836;Marseille|France|43.297|5.370;Brussels|Belgium|50.850|4.352;Amsterdam|Netherlands|52.370|4.895;" +
            "Rotterdam|Netherlands|51.924|4.478;Luxembourg|Luxembourg|49.612|6.130;Berlin|Germany|52.520|13.405;Hamburg|Germany|53.551|9.994;Munich|Germany|48.135|11.582;" +
            "Frankfurt|Germany|50.110|8.682;Cologne|Germany|50.938|6.960;Zurich|Switzerland|47.377|8.541;Geneva|Switzerland|46.204|6.143;Bern|Switzerland|46.948|7.447;" +
            "Vienna|Austria|48.208|16.373;Prague|Czechia|50.075|14.438;Warsaw|Poland|52.230|21.012;Krakow|Poland|50.065|19.945;Budapest|Hungary|47.498|19.040;" +
            "Bratislava|Slovakia|48.149|17.107;Ljubljana|Slovenia|46.057|14.506;Zagreb|Croatia|45.815|15.982;Belgrade|Serbia|44.787|20.457;Sarajevo|Bosnia and Herzegovina|43.856|18.413;" +
            "Bucharest|Romania|44.427|26.103;Sofia|Bulgaria|42.698|23.322;Athens|Greece|37.984|23.728;Skopje|North Macedonia|41.998|21.425;Tirana|Albania|41.328|19.819;" +
            "Rome|Italy|41.903|12.496;Milan|Italy|45.464|9.190;Naples|Italy|40.852|14.268;Madrid|Spain|40.417|-3.704;Barcelona|Spain|41.385|2.173;Valencia|Spain|39.470|-0.376;" +
            "Lisbon|Portugal|38.722|-9.139;Porto|Portugal|41.158|-8.629;Valletta|Malta|35.899|14.514;Nicosia|Cyprus|35.186|33.382;Kyiv|Ukraine|50.450|30.523;" +
            "Minsk|Belarus|53.904|27.562;Chisinau|Moldova|47.011|28.864;Moscow|Russia|55.756|37.617;Saint Petersburg|Russia|59.939|30.316;Novosibirsk|Russia|55.008|82.935;" +
            "Istanbul|Turkey|41.008|28.978;Ankara|Turkey|39.933|32.860;Tbilisi|Georgia|41.716|44.783;Yerevan|Armenia|40.179|44.499;Baku|Azerbaijan|40.409|49.867;" +
            "Tel Aviv|Israel|32.085|34.782;Jerusalem|Israel|31.769|35.216;Amman|Jordan|31.954|35.911;Beirut|Lebanon|33.894|35.502;Riyadh|Saudi Arabia|24.713|46.675;" +
            "Jeddah|Saudi Arabia|21.486|39.193;Dubai|United Arab Emirates|25.205|55.271;Abu Dhabi|United Arab Emirates|24.454|54.377;Doha|Qatar|25.286|51.531;" +
            "Kuwait City|Kuwait|29.376|47.977;Manama|Bahrain|26.229|50.586;Muscat|Oman|23.588|58.383;Tehran|Iran|35.689|51.389;Baghdad|Iraq|33.315|44.366;" +
            "Cairo|Egypt|30.044|31.236;Alexandria|Egypt|31.200|29.919;Casablanca|Morocco|33.573|-7.590;Rabat|Morocco|34.020|-6.841;Algiers|Algeria|36.754|3.059;" +
            "Tunis|Tunisia|36.806|10.181;Lagos|Nigeria|6.524|3.379;Abuja|Nigeria|9.077|7.399;Accra|Ghana|5.604|-0.187;Dakar|Senegal|14.716|-17.467;" +
            "Nairobi|Kenya|-1.292|36.822;Addis Ababa|Ethiopia|8.980|38.757;Kampala|Uganda|0.348|32.582;Dar es Salaam|Tanzania|-6.792|39.208;Kigali|Rwanda|-1.944|30.062;" +
            "Johannesburg|South Africa|-26.204|28.047;Cape Town|South Africa|-33.925|18.424;Pretoria|South Africa|-25.747|28.229;Luanda|Angola|-8.839|13.289;Kinshasa|DR Congo|-4.442|15.266;" +
            "Karachi|Pakistan|24.861|67.001;Lahore|Pakistan|31.520|74.359;Islamabad|Pakistan|33.684|73.048;New Delhi|India|28.614|77.209;Mumbai|India|19.076|72.878;" +
            "Bangalore|India|12.972|77.595;Chennai|India|13.083|80.271;Hyderabad|India|17.385|78.487;Kolkata|India|22.573|88.364;Dhaka|Bangladesh|23.810|90.413;" +
            "Kathmandu|Nepal|27.717|85.324;Colombo|Sri Lanka|6.927|79.861;Almaty|Kazakhstan|43.238|76.946;Astana|Kazakhstan|51.169|71.449;Tashkent|Uzbekistan|41.299|69.240;" +
            "Beijing|China|39.904|116.407;Shanghai|China|31.230|121.474;Shenzhen|China|22.543|114.058;Guangzhou|China|23.129|113.264;Chengdu|China|30.573|104.066;" +
            "Hong Kong|Hong Kong|22.320|114.169;Taipei|Taiwan|25.033|121.565;Seoul|South Korea|37.567|126.978;Busan|South Korea|35.180|129.076;Tokyo|Japan|35.676|139.650;" +
            "Osaka|Japan|34.694|135.502;Sapporo|Japan|43.062|141.354;Ulaanbaatar|Mongolia|47.886|106.906;Bangkok|Thailand|13.756|100.502;Hanoi|Vietnam|21.028|105.854;" +
            "Ho Chi Minh City|Vietnam|10.823|106.630;Kuala Lumpur|Malaysia|3.139|101.687;Singapore|Singapore|1.352|103.820;Jakarta|Indonesia|-6.209|106.846;" +
            "Manila|Philippines|14.600|120.984;Phnom Penh|Cambodia|11.556|104.928;Yangon|Myanmar|16.840|96.173;Sydney|Australia|-33.869|151.209;" +
            "Melbourne|Australia|-37.814|144.963;Brisbane|Australia|-27.470|153.026;Perth|Australia|-31.951|115.861;Adelaide|Australia|-34.929|138.601;" +
            "Canberra|Australia|-35.281|149.130;Auckland|New Zealand|-36.849|174.763;Wellington|New Zealand|-41.287|174.776;" +
            "New York|United States|40.713|-74.006;Washington|United States|38.907|-77.037;Boston|United States|42.360|-71.059;Philadelphia|United States|39.953|-75.165;" +
            "Atlanta|United States|33.749|-84.388;Miami|United States|25.762|-80.192;Chicago|United States|41.878|-87.630;Dallas|United States|32.777|-96.797;" +
            "Houston|United States|29.760|-95.370;Denver|United States|39.739|-104.990;Phoenix|United States|33.448|-112.074;Los Angeles|United States|34.052|-118.244;" +
            "San Francisco|United States|37.775|-122.419;Seattle|United States|47.606|-122.332;Minneapolis|United States|44.978|-93.265;Detroit|United States|42.331|-83.046;" +
            "Toronto|Canada|43.653|-79.383;Montreal|Canada|45.502|-73.567;Vancouver|Canada|49.283|-123.121;Ottawa|Canada|45.421|-75.697;Calgary|Canada|51.045|-114.072;" +
            "Mexico City|Mexico|19.433|-99.133;Guadalajara|Mexico|20.659|-103.350;Monterrey|Mexico|25.686|-100.316;Havana|Cuba|23.113|-82.366;Panama City|Panama|8.983|-79.517;" +
            "San Jose|Costa Rica|9.928|-84.091;Guatemala City|Guatemala|14.634|-90.507;Bogota|Colombia|4.711|-74.072;Medellin|Colombia|6.244|-75.581;Caracas|Venezuela|10.481|-66.904;" +
            "Quito|Ecuador|-0.181|-78.468;Lima|Peru|-12.046|-77.043;La Paz|Bolivia|-16.490|-68.119;Santiago|Chile|-33.449|-70.669;Buenos Aires|Argentina|-34.604|-58.382;" +
            "Montevideo|Uruguay|-34.901|-56.165;Asuncion|Paraguay|-25.264|-57.576;Sao Paulo|Brazil|-23.551|-46.633;Rio de Janeiro|Brazil|-22.907|-43.173;Brasilia|Brazil|-15.794|-47.882";

        static List<City> all;
        public static List<City> All
        {
            get
            {
                if (all != null) return all;
                var l = new List<City>();
                foreach (var e in Data.Split(';'))
                {
                    var p = e.Split('|');
                    l.Add(new City { Name = p[0], Country = p[1], Lat = double.Parse(p[2], CultureInfo.InvariantCulture), Lon = double.Parse(p[3], CultureInfo.InvariantCulture) });
                }
                all = l;
                return l;
            }
        }
    }
}
