using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AxiomPackagePriority;

static class GameDb
{
    internal static string Endpoint = "https://query.wikidata.org/sparql";

    static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "AxiomPackagePriority/1.0" } } };

    public static bool? IsGame(GameEntry game)
    {
        bool? named = Ask(game.Name, game.StoreId);
        if (named == true || string.IsNullOrWhiteSpace(game.Product) || game.Product.Equals(game.Name, StringComparison.OrdinalIgnoreCase)) return named;
        bool? product = Ask(game.Product, null);
        return product == true ? true : named == null || product == null ? null : false;
    }

    static bool? Ask(string name, string? storeId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            string query = storeId is string id && id.StartsWith("steam:", StringComparison.Ordinal)
                ? $$"""ASK { ?item wdt:P1733 "{{Regex.Replace(id[6..], @"\D", "")}}" ; wdt:P31 wd:Q7889 }"""
                : $$"""
                    ASK {
                      SERVICE wikibase:mwapi {
                        bd:serviceParam wikibase:endpoint "www.wikidata.org" ; wikibase:api "Search" ; mwapi:srsearch "{{Regex.Replace(name, @"[^\p{L}\p{N}]+", " ")}} haswbstatement:P31=Q7889" ; mwapi:srlimit "50" .
                        ?item wikibase:apiOutputItem mwapi:title .
                      }
                      ?item rdfs:label|skos:altLabel ?name .
                      FILTER(LANG(?name) IN ("en", "mul") && LCASE(REPLACE(STR(?name), "[^\\p{L}\\p{N}]", "")) = "{{Regex.Replace(name, @"[^\p{L}\p{N}]", "").ToLowerInvariant()}}")
                    }
                    """;
            while (true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint + "?format=json&query=" + Uri.EscapeDataString(query));
                using var response = Client.Send(request, timeout.Token);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    timeout.Token.WaitHandle.WaitOne(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1));
                    continue;
                }
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(response.Content.ReadAsStream(timeout.Token));
                return document.RootElement.GetProperty("boolean").GetBoolean();
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
