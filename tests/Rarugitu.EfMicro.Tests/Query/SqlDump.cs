namespace Rarugitu.EfMicro.Tests.Queries;

public class SqlDump
{
    public static IEnumerable<(string Name, Func<LibraryContext, string> Render)> Queries()
    {
        var ids = new[] { 1, 2, 3 };
        var list = new List<int> { 4, 5 };
        string? nullName = null;
        var name = "a%b_c[d";
        yield return ("where_simple", db => db.Authors.Where(a => a.IsActive && a.Name == "x").ToQueryString());
        yield return ("neg_nullable_eq", db => db.Authors.Where(a => !(a.Country == a.Name)).ToQueryString());
        yield return ("neg_both_nullable", db => db.Books.Where(b => !(b.Pages == b.Author!.Rating)).ToQueryString());
        yield return ("neg_nullable_bool_true", db => db.Books.Where(b => !(b.IsAvailable == true)).ToQueryString());
        yield return ("nullable_bool_ne", db => db.Books.Where(b => b.IsAvailable != false).ToQueryString());
        yield return ("demorgan", db => db.Authors.Where(a => !(a.Country == "PL" && a.Rating > 3)).ToQueryString());
        yield return ("converted_bool", db => db.Authors.Where(a => a.IsVip).ToQueryString());
        yield return ("converted_bool_not", db => db.Authors.Where(a => !a.IsVip || a.IsActive).ToQueryString());
        yield return ("converted_bool_proj", db => db.Authors.Select(a => new { a.Id, a.IsVip, Both = a.IsVip && a.IsActive }).ToQueryString());
        yield return ("contains_array", db => db.Authors.Where(a => ids.Contains(a.Id)).ToQueryString());
        yield return ("contains_list_neg", db => db.Authors.Where(a => !list.Contains(a.Id)).ToQueryString());
        yield return ("contains_literal", db => db.Authors.Where(a => new[] { "PL", "DE" }.Contains(a.Country)).ToQueryString());
        yield return ("count_after_paging", db => db.Authors.OrderBy(a => a.Id).Skip(1).Take(2).Sql(q => q.Count()));
        yield return ("complex_null", db => db.Authors.Where(a => a.Contact == null).ToQueryString());
        yield return ("string_methods", db => db.Authors.Where(a => a.Name.Contains(name) && a.Name.StartsWith("ab") && a.Country!.EndsWith(a.Name)).ToQueryString());
        yield return ("string_funcs", db => db.Authors.Select(a => new { U = a.Name.ToUpper(), L = a.Name.Length, S = a.Name.Substring(1, 2), I = a.Name.IndexOf("x"), R = a.Name.Replace("a", "b"), T = a.Name.Trim(), E = string.IsNullOrEmpty(a.Country), C = a.Name + "-" + a.Country + a.Id }).ToQueryString());
        yield return ("math", db => db.Books.Select(b => new { A = Math.Abs(b.Price), R = Math.Round(b.Price, 1), F = Math.Floor(b.Price), M = Math.Max(b.Price, 10m) }).ToQueryString());
        yield return ("dates", db => db.Books.Where(b => b.PublishedAt.Year == 2020 && b.PublishedAt.AddDays(3) > DateTime.UtcNow).Select(b => b.PublishedAt.Month).ToQueryString());
        yield return ("dateonly", db => db.Events.Where(e => e.Day.Year == 2020 && e.At.Hour > 3 && e.Starts.Day == 2).ToQueryString());
        yield return ("like", db => db.Authors.Where(a => MicroFunctions.Like(a.Name, "%x%")).ToQueryString());
        yield return ("null_param", db => db.Authors.Where(a => a.Country == nullName).ToQueryString());
        yield return ("coalesce_cond", db => db.Authors.Select(a => new { N = a.Country ?? "none", C = a.Rating > 3 ? "good" : "bad" }).ToQueryString());
        yield return ("hasflag", db => db.Books.Where(b => b.Genre.HasFlag(Genre.Science)).ToQueryString());
        yield return ("first", db => db.Authors.OrderBy(a => a.Name).Sql(q => q.First(a => a.Id > 1)));
        yield return ("single", db => db.Authors.Sql(q => q.SingleOrDefault(a => a.Id == 1)));
        yield return ("last", db => db.Authors.OrderBy(a => a.Name).Sql(q => q.Last()));
        yield return ("any_all", db => db.Authors.Sql(q => q.Any(a => a.IsActive)));
        yield return ("all", db => db.Authors.Sql(q => q.All(a => a.Rating > 2)));
        yield return ("sum_avg", db => db.Books.Sql(q => q.Sum(b => b.Price)));
        yield return ("avg_int", db => db.Books.Sql(q => q.Average(b => b.Pages)));
        yield return ("max", db => db.Books.Sql(q => q.Max(b => b.Price)));
        yield return ("distinct", db => db.Authors.Select(a => a.Country).Distinct().ToQueryString());
        yield return ("nav_where", db => db.Books.Where(b => b.Author!.Name == "x").ToQueryString());
        yield return ("nav_count", db => db.Authors.Where(a => a.Books.Count > 2).ToQueryString());
        yield return ("nav_any", db => db.Authors.Where(a => a.Books.Any(b => b.Price > 10)).ToQueryString());
        yield return ("include", db => db.Authors.Include(a => a.Books).ToQueryString());
        yield return ("include_then", db => db.Authors.Include(a => a.Books).ThenInclude(b => b.Reviews).ToQueryString());
        yield return ("include_split", db => db.Authors.Include(a => a.Books).AsSplitQuery().ToQueryString());
        yield return ("include_paged", db => db.Authors.OrderBy(a => a.Name).Take(5).Include(a => a.Books.Where(b => b.Price > 5).OrderBy(b => b.Title)).ToQueryString());
        yield return ("include_ref", db => db.Books.Include(b => b.Author).ToQueryString());
        yield return ("m2m", db => db.Books.Include(b => b.Tags).ThenInclude(t => t.Tag).ToQueryString());
        yield return ("join", db => db.Books.Join(db.Authors, b => b.AuthorId, a => a.Id, (b, a) => new { b.Title, a.Name }).ToQueryString());
        yield return ("left_join", db => db.Authors.LeftJoin(db.Books, a => a.Id, b => b.AuthorId, (a, b) => new { a.Name, Title = b == null ? null : b.Title }).ToQueryString());
        yield return ("groupjoin", db => (from a in db.Authors join b in db.Books on a.Id equals b.AuthorId into bs from b in bs.DefaultIfEmpty() select new { a.Name, b!.Title }).ToQueryString());
        yield return ("groupby", db => db.Books.GroupBy(b => b.AuthorId).Select(g => new { g.Key, Count = g.Count(), Max = g.Max(b => b.Price), Cheap = g.Count(b => b.Price < 10) }).ToQueryString());
        yield return ("groupby_having", db => db.Books.GroupBy(b => new { b.AuthorId, b.Genre }).Where(g => g.Count() > 1).Select(g => new { g.Key.AuthorId, g.Key.Genre, S = g.Sum(b => b.Price) }).ToQueryString());
        yield return ("union", db => db.Authors.Select(a => a.Name).Union(db.Tags.Select(t => t.Label)).ToQueryString());
        yield return ("concat", db => db.Authors.Where(a => a.Id < 3).Concat(db.Authors.Where(a => a.Id > 10)).ToQueryString());
        yield return ("collection_proj", db => db.Authors.Select(a => new { a.Name, Titles = a.Books.Where(b => b.Price > 1).Select(b => b.Title).ToList() }).ToQueryString());
        yield return ("dto", db => db.Books.Select(b => new BookDto { Id = b.Id, Title = b.Title, AuthorName = b.Author!.Name }).ToQueryString());
        yield return ("record_dto", db => db.Authors.Select(a => new AuthorDto(a.Id, a.Name)).ToQueryString());
        yield return ("ignore_filters", db => db.Books.IgnoreQueryFilters(["SoftDelete"]).ToQueryString());
        yield return ("selectmany", db => db.Authors.SelectMany(a => a.Books).ToQueryString());
        yield return ("selectmany_where", db => db.Authors.SelectMany(a => a.Books.Where(b => b.Price > 3), (a, b) => new { a.Name, b.Title }).ToQueryString());
        yield return ("cast", db => db.Books.Select(b => (double)b.Price).ToQueryString());
        yield return ("guid", db => db.Events.Where(e => e.Id == Guid.Empty).ToQueryString());
        yield return ("orderby_thenby", db => db.Books.OrderBy(b => b.AuthorId).ThenByDescending(b => b.Price).Skip(2).Take(3).ToQueryString());
        yield return ("nullable_value", db => db.Books.Where(b => b.Pages.HasValue && b.Pages.Value > 3).ToQueryString());
        yield return ("getvalueordefault", db => db.Books.Where(b => b.Pages.GetValueOrDefault() > 3).ToQueryString());
        yield return ("bool_proj_nullable", db => db.Books.Select(b => new { b.Id, Cheap = b.Pages > 3 }).ToQueryString());
        yield return ("min_empty", db => db.Books.Sql(q => q.Min(b => b.Pages)));
        yield return ("elementat", db => db.Books.OrderBy(b => b.Id).Sql(q => q.ElementAt(3)));
        yield return ("enum_compare", db => db.Books.Where(b => b.Genre == Genre.Fiction).ToQueryString());
        yield return ("complex_member", db => db.Authors.Where(a => a.Contact.Email == "x").Select(a => a.Contact).ToQueryString());
        yield return ("tostring", db => db.Books.Select(b => b.Id.ToString()).ToQueryString());
        yield return ("nav_projection", db => db.Reviews.Select(r => new { r.Stars, r.Book!.Title, r.Book.Author!.Name }).ToQueryString());
        yield return ("subquery_first", db => db.Authors.Select(a => new { a.Name, Latest = a.Books.OrderByDescending(b => b.PublishedAt).Select(b => b.Title).FirstOrDefault() }).ToQueryString());
        yield return ("contains_subquery", db => db.Authors.Where(a => db.Books.Select(b => b.AuthorId).Contains(a.Id)).ToQueryString());
        yield return ("tag", db => db.Authors.TagWith("hello").ToQueryString());
        yield return ("right_join", db => db.Books.RightJoin(db.Authors, b => b.AuthorId, a => a.Id, (b, a) => new { a.Name, b!.Title }).ToQueryString());
        yield return ("except", db => db.Authors.Select(a => a.Id).Except(db.Books.Select(b => b.AuthorId)).ToQueryString());
        yield return ("reverse", db => db.Authors.OrderBy(a => a.Id).Reverse().ToQueryString());
        var newPrice = 9.5m;
        yield return ("left_join_nullable_int", db => db.Authors.LeftJoin(db.Books, a => a.Id, b => b.AuthorId, (a, b) => new { a.Name, BookId = b == null ? (int?)null : b.Id }).ToQueryString());
        yield return ("delete_simple", db => db.Books.Where(b => b.Price < 5).DeleteSql());
        yield return ("delete_nav", db => db.Books.Where(b => b.Author!.Name == "x").DeleteSql());
        yield return ("delete_take", db => db.Books.OrderBy(b => b.Id).Take(3).DeleteSql());
        yield return ("delete_composite_take", db => db.BookTags.OrderBy(b => b.TagId).Take(3).DeleteSql());
        yield return ("update_const", db => db.Books.Where(b => b.Pages > 3).UpdateSql(s => s.SetProperty(b => b.Price, newPrice).SetProperty(b => b.Title, b => b.Title + "!")));
        yield return ("update_nav", db => db.Books.Where(b => b.Author!.IsActive).UpdateSql(s => s.SetProperty(b => b.Title, b => b.Author!.Name)));
        yield return ("update_complex", db => db.Authors.UpdateSql(s => s.SetProperty(a => a.Contact.Email, (string?)null).SetProperty(a => a.IsVip, true)));
        yield return ("update_take", db => db.Authors.OrderBy(a => a.Name).Take(2).UpdateSql(s => s.SetProperty(a => a.Rating, a => a.Rating + 1)));
        yield return ("isnullorws", db => db.Authors.Where(a => string.IsNullOrWhiteSpace(a.Country)).ToQueryString());
    }

    [Fact]
    public void Dump()
    {
        var path = Environment.GetEnvironmentVariable("EFMICRO_DUMP");
        if (path is null)
        {
            return;
        }

        var output = new System.Text.StringBuilder();
        foreach (var (name, render) in Queries())
        {
            foreach (var (provider, db) in new[] { ("PG", LibraryContexts.Npgsql()), ("SS", LibraryContexts.SqlServer()) })
            {
                output.Append("==== ").Append(name).Append(' ').AppendLine(provider);
                try
                {
                    output.AppendLine(render(db));
                }
                catch (Exception e)
                {
                    output.AppendLine("!!! " + e.GetType().Name + ": " + e.Message);
                    output.AppendLine(e.StackTrace?.Split('\n').Take(6).Aggregate((x, y) => x + "\n" + y));
                }
            }
        }

        File.WriteAllText(path, output.ToString());
    }
}
