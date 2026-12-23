using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StashPlaybill.Core;

var failed = 0;
var ran = 0;
void Is<T>(string what, T got, T want)
{
    ran++;
    if (!EqualityComparer<T>.Default.Equals(got, want))
    {
        failed++;
        Console.WriteLine($"FAIL {what}\n  got:  {got}\n  want: {want}");
    }
}

string J(IEnumerable<string>? x) => x is null ? "null" : string.Join("|", x);
string C(IEnumerable<Change> x) => string.Join(" ; ", x.Select(c => $"{c.Field}:{c.Before}>{c.After}"));

var scene = StashScene.Parse(JsonDocument.Parse("""
{"id":"7","title":" First ","code":"","details":"Text","director":"Dan Director","date":"2020-05","rating100":80,"organized":true,
 "updated_at":"2026-12-22T20:01:29Z","files":[{"path":"/data/Other/A/one.mp4"}],"paths":{"screenshot":"http://s/scene/7/screenshot?t=1"},
 "studio":{"name":"Blacked","image_path":"http://s/studio/1/image?t=1","parent_studio":{"name":"Vixen Media Group","image_path":"x"}},
 "tags":[{"name":"HD"},{"name":"Outdoor"}],
 "performers":[{"id":"1","name":"Anna A","disambiguation":"II","gender":"FEMALE","image_path":"p1"},{"id":"2","name":"Bob B","disambiguation":"","gender":"MALE","image_path":"p2"},
               {"id":"3","name":"Kim K","disambiguation":"","gender":null,"image_path":"p3"}]}
""").RootElement);
Is("title is trimmed", scene.Title, "First");
Is("year and month become the first day", scene.Date, new DateTime(2020, 5, 1));
Is("no gender is empty", scene.Performers[2].Gender, "");

var plain = new RuleSet();
var strict = new RuleSet
{
    KeepDirectors = false, HiddenGenders = new HashSet<string> { "MALE" }, HiddenTags = RuleSet.Names("hd\n"), Studios = StudioStyle.StudioOnly, ContentRating = "XXX",
};
string People(RuleSet r) => J(Rules.Build(scene, r).People?.Select(p => (p.IsDirector ? "D:" : string.Empty) + p.Name));
Is("nothing hidden", People(plain), "Anna A|Bob B|Kim K|D:Dan Director");
Is("men and directors hidden, unknown gender stays", People(strict), "Anna A|Kim K");
Is("always show wins", People(strict with { AlwaysShownPeople = RuleSet.Names(" bob b ") }), "Anna A|Bob B|Kim K");
Is("hide by name", People(plain with { HiddenPeople = RuleSet.Names("KIM K\r\nDan Director") }), "Anna A|Bob B");
Is("disambiguation", People(strict with { AddDisambiguation = true }), "Anna A (II)|Kim K");
Is("left out has reasons", J(Rules.Build(scene, strict).LeftOut.Select(l => l.Name + "=" + l.Why)), "Bob B=MALE|Dan Director=director");
Is("tags hidden", J(Rules.Build(scene, strict).Tags), "Outdoor");
Is("tags as genres", J(Rules.Build(scene, plain with { Tags = TagStyle.Genres }).Genres), "HD|Outdoor");
Is("both studios", J(Rules.Build(scene, plain).Studios), "Vixen Media Group|Blacked");
Is("network only", J(Rules.Build(scene, plain with { Studios = StudioStyle.NetworkOnly }).Studios), "Vixen Media Group");
Is("no network: the studio itself", J(Rules.Build(scene with { Studio = new StashStudio("Solo", "", "", "") }, plain with { Studios = StudioStyle.NetworkOnly }).Studios), "Solo");

Is("ready", Rules.IsReady(scene, plain), true);
Is("not ready without a title", Rules.IsReady(scene with { Title = "" }, plain), false);
Is("not ready with only a title", Rules.IsReady(scene with { Studio = null, Performers = [] }, plain), false);
Is("organized wanted", Rules.IsReady(scene with { Organized = false }, plain with { Ready = ReadyWhen.Organized }), false);

// what Jellyfin has after the old plugin: the director and the man are both "actors"
var now = new Current
{
    Title = "First", Overview = "Text\r\n", Date = new DateTime(2020, 5, 1), Year = 2020, Rating = 8f, ContentRating = "XXX",
    Studios = ["blacked"], Tags = ["Outdoor"], People = [new("Dan Director", "Actor"), new("ANNA A", "Actor"), new("Bob B", "Actor"), new("Kim K", "Actor"), new("Wes W", "Writer")],
};
var want = Rules.Build(scene, strict);
Is("only people change", C(Compare.Changes(now, want, false)), "people:Dan Director, ANNA A, Bob B, Kim K, Wes W (writer)>Anna A, Kim K, Wes W (writer)");
Is("cast locked", C(Compare.Changes(now with { Locked = new HashSet<string> { "Cast" } }, want, false)), "");
Is("whole title locked", C(Compare.Changes(new Current { Locked = new HashSet<string> { "*" } }, want, false)), "");
var done = now with { People = Compare.PeopleAfter(now, want, false) };
Is("a second time there is nothing left", C(Compare.Changes(done, want, false)), "");
var empty = new StashScene { Id = "8", Title = "T", Studio = new StashStudio("S", "", "", "") };
Is("what Stash doesn't know stays", C(Compare.Changes(now with { Title = "T", Studios = ["S"], Tags = [] }, Rules.Build(empty, plain), true)), "");
Is("late data fills an empty title", J(Compare.Changes(new Current { Title = "one" }, want, false).Select(c => c.Field)), "title|description|date|rating|content rating|studio|tags|people");
Is("a leftover director goes when they're off", C(Compare.Changes(done with { People = [.. done.People, new("X", "Director")] }, want, false)), "people:Anna A, Kim K, Wes W (writer), X (director)>Anna A, Kim K, Wes W (writer)");
Is("a director stays when they're on and Stash has none", C(Compare.Changes(done with { People = [new("X", "Director")] }, Rules.Build(empty with { Title = "First" }, plain), true).Where(c => c.Field == "people")), "");

Is("a genre from the file stays", C(Compare.Changes(done with { Genres = ["Adult"] }, want, false)), "");
Is("an empty studio name is no change", C(Compare.Changes(done with { Studios = ["Blacked", ""] }, want, false)), "");
Is("no tags in Stash: Jellyfin's stay", C(Compare.Changes(done with { Title = "T", Studios = ["S"] }, Rules.Build(empty, plain), true)), "");
Is("all tags hidden: they go", C(Compare.Changes(done, Rules.Build(scene, strict with { HiddenTags = RuleSet.Names("HD\nOutdoor") }), false)), "tags:Outdoor>");

var map = new PathMap("/media/x/", "/data");
Is("to stash", map.ToStash("/media/x/a.mp4"), "/data/a.mp4");
Is("to jellyfin", map.ToJellyfin("/data/a.mp4"), "/media/x/a.mp4");
Is("whole folders only", map.ToJellyfin("/database/a.mp4"), "/database/a.mp4");
Is("no mapping", new PathMap("", "").ToStash("/data/a"), "/data/a");

var two = scene with { Id = "9", Paths = ["/data/Other/B/two.mp4"] };
var m = new Matcher([scene, two], new PathMap("", ""));
Is("by path", m.Find("/data/Other/A/one.mp4", "9")?.Id, "7");
Is("by id with the same file name", m.Find("/elsewhere/two.mp4", "9")?.Id, "9");
Is("id of another file doesn't count", m.Find("/elsewhere/three.mp4", "9")?.Id, null);
Is("double file: no answer", new Matcher([scene, scene with { Id = "10" }], new PathMap("", "")).Find("/data/Other/A/one.mp4", null)?.Id, null);
Is("folders in use", J(m.FoldersInUse(["/data/Movies", "/data/Other", "/data/Oth"], ["/data/Movies/x.mkv", "/data/Other/A/one.mp4"])), "/data/Other");

Is("earlier utc", StampWindow.Earlier("2026-12-22T01:30:00Z", TimeSpan.FromHours(2)), "2026-12-21T23:30:00Z");
Is("earlier keeps the zone", StampWindow.Earlier("2026-12-22T01:30:00-05:00", TimeSpan.FromHours(2)), "2026-12-21T23:30:00-05:00");
Is("no key in a wrong address", StashClient.Clean(" http://a:9999/graphql/ "), "http://a:9999");
Is("silhouette", StashClient.IsPlaceholder("http://s/performer/1/image?t=1&default=true"), true);

Guid G(int n) => new(n, 0, 0, new byte[8]);
CollectionTitle[] shelf =
[
    new(G(1), "One", "Net", ["Anna A", "anna a"]), new(G(2), "One", "Net", ["Anna A"]), new(G(3), "Two", "Net", ["Kim K"]),
    new(G(4), "Net", "", []), new(G(5), "Solo", "", ["Anna A"]), new(G(6), "", "", ["Solo"]),
];
string Plan(CollectionRules r) => J(CollectionPlan.Make(shelf, r).Select(c => $"{c.Name}({c.Kind}):{c.Titles.Count}"));
Is("studios from two", Plan(new() { Studios = true, StudioMin = 2 }), "One(studio):2");
Is("studios, any", Plan(new() { Studios = true }), "One(studio):2|Net(studio):1|Solo(studio):1|Two(studio):1");
Is("one of ours stays below the minimum", Plan(new() { Studios = true, StudioMin = 2, Keep = RuleSet.Names("two") }), "One(studio):2|Two(studio):1");
Is("networks count their own titles too", Plan(new() { Networks = true, NetworkMin = 4 }), "Net(network):4");
Is("a network is no studio as well", Plan(new() { Networks = true, Studios = true, StudioMin = 2 }), "Net(network):4|One(studio):2");
Is("performers once per title", Plan(new() { Performers = true, PerformerMin = 3 }), "Anna A(performer):3");
Is("same name shares one", Plan(new() { Performers = true, Studios = true, Skip = RuleSet.Names("anna a\nOne\nTwo\nNet\nKim K") }), "Solo(performer + studio):2");

var anna = StashPerson.Parse(JsonDocument.Parse("""{"id":"1","name":"Anna A","birthdate":"1990-02-03","death_date":null,"country":"CZ","rating100":null,"alias_list":["Ann","Annie"],"details":"","updated_at":"x","urls":["nope","https://a.example/anna"],"tags":[{"name":"HD"},{"name":"Tall"}],"stash_ids":[{"endpoint":"https://theporndb.net/graphql","stash_id":"t"},{"endpoint":"https://stashdb.org/graphql","stash_id":"abc"}]}""").RootElement);
Is("links", anna.Links, new StashLinks("https://a.example/anna", "abc"));
Is("country written out as it is", StashPerson.CountryName("Brazil"), "Brazil");
Is("country code", StashPerson.CountryName("BR"), "Brazil");
Is("empty page gets everything", J(PersonRules.Changes(new CurrentPage(), anna, strict)), "birthday|country|aliases|tags");
var page = new CurrentPage { Born = new DateTime(1990, 2, 3), Places = [anna.Country], Aliases = "Ann, Annie", Tags = ["Tall"], Overview = "own", Genres = ["x"] };
Is("nothing left, own bio stays", J(PersonRules.Changes(page, anna, strict)), "");
Is("locked person", J(PersonRules.Changes(new CurrentPage { Locked = new HashSet<string> { "*" } }, anna, strict)), "");

Rgb[] Fill(params (int N, Rgb C)[] x) => x.SelectMany(y => Enumerable.Repeat(y.C, y.N)).ToArray();
Rgb white = new(255, 255, 255), black = new(0, 0, 0), pink = new(255, 150, 220);
Is("white logo: dark card", CardColor.For(Fill((100, white)), 0.3).R < 80, true);
Is("black logo: pale card", CardColor.For(Fill((100, black)), 0.3).R > 180, true);
Is("black and pink: gray card", CardColor.For(Fill((30, black), (70, pink)), 0.5).R is > 90 and < 140, true);
Is("nothing to see", CardColor.For([], 0).R, 32d);

StashScene Shot(string studio, string parent, string tags, string people) => new()
{
    Id = "1", Studio = studio.Length == 0 ? null : new StashStudio("S" + studio, "", parent.Length == 0 ? "" : "S" + parent, "") { Id = studio, ParentId = parent },
    TagIds = tags.Split(' '), Performers = people.Split(' ').Select(p => new StashPerformer(p, "P" + p, "", "", "")).ToList(),
};
var own = new OwnRule { Id = "a", Name = "Mix", Studios = ["5"], Tags = ["1", "2"], NotTags = ["9"] };
Is("studio and one of the tags", own.Fits(Shot("5", "", "2 3", "7")), true);
Is("a network counts for its studios", own.Fits(Shot("6", "5", "1", "7")), true);
Is("another studio doesn't fit", own.Fits(Shot("6", "", "1", "7")), false);
Is("no studio doesn't fit", own.Fits(Shot("", "", "1", "7")), false);
Is("a tag that must not be there", own.Fits(Shot("5", "", "1 9", "7")), false);
Is("all tags", (own with { AllTags = true }).Fits(Shot("5", "", "1", "7")), false);
Is("all performers", new OwnRule { Performers = ["7", "8"], AllPerformers = true }.Fits(Shot("", "", "1", "7 8 9")), true);
Is("only 'not' is no rule", new OwnRule { Id = "a", Name = "x", NotTags = ["1"] }.IsComplete, false);
var all = CollectionPlan.All([(G(1), Shot("5", "", "1", "7")), (G(2), Shot("5", "", "3", "7"))],
    [own with { Name = "One" }, own with { Id = "b", Name = "None", Tags = ["77"] }], CollectionPlan.Make(shelf, new() { Studios = true, StudioMin = 2 }));
Is("own rule goes before the automatic one, empty ones aren't made", J(all.Select(c => $"{c.Name}({c.Kind}):{c.Titles.Count}:{c.Key}")), "One(own rule):1:rule:a");
var auto = AutoCollections.Parse("""<C><TitleMatchPairs><TitleMatchPair><TitleMatch>Gangbang</TitleMatch><CollectionName>GB</CollectionName><MatchType>Tag</MatchType></TitleMatchPair><TitleMatchPair><TitleMatch>John Wick</TitleMatch><CollectionName>John Wick</CollectionName><MatchType>Title</MatchType></TitleMatchPair></TitleMatchPairs><ExpressionCollections><E><CollectionName>Bus inter</CollectionName><Expression>STUDIO "Bang Bus" AND TAG "Interracial"</Expression></E><E><CollectionName>No</CollectionName><Expression>TAG "a" OR TAG "b"</Expression></E></ExpressionCollections></C>""");
Is("auto collections", string.Join(" ; ", auto.Select(a => a.Name + "=" + string.Join("&", a.Parts.Select(p => p.Kind + ":" + p.Text)))), "GB=tag:Gangbang ; Bus inter=studio:Bang Bus&tag:Interracial");
Is("broken file", AutoCollections.Parse("<x").Count, 0);

List<Guid> T(params int[] n) => n.Select(G).ToList();
string Turn(int number, int others, List<Guid> ours, bool change, params int[] titles)
{
    var (keep, add) = PicturePlan.Next(number, others, ours, T(titles), id => id != G(3), change, null);
    return "keep " + J(keep.Select(k => titles.First(t => G(t) == k).ToString())) + " add " + J(add.Select(k => titles.First(t => G(t) == k).ToString()));
}

Is("empty collection: best first, one without a picture is skipped", Turn(3, 0, [], false, 1, 2, 3, 4, 5), "keep  add 1|2|4");
Is("enough already", Turn(2, 0, T(1, 2), false, 1, 2, 4), "keep 1|2 add ");
Is("one more", Turn(3, 0, T(1, 2), false, 1, 2, 4), "keep 1|2 add 4");
Is("someone else's count", Turn(3, 2, T(1), false, 1, 2, 4), "keep 1 add ");
Is("all are someone else's", Turn(1, 2, [], true, 1, 2, 4), "keep  add ");
Is("time for others", Turn(2, 0, T(1, 2), true, 1, 2, 4, 5), "keep  add 4|5");
Is("few titles: the newest stays", Turn(2, 0, T(1, 2), true, 1, 2, 4), "keep 2 add 4");
Is("one title keeps its picture", Turn(1, 0, T(1), true, 1), "keep 1 add ");
Is("fewer wanted", Turn(1, 0, T(1, 2), false, 1, 2, 4), "keep 2 add ");
var six = new DateTime(2026, 1, 8, 6, 0, 0, DateTimeKind.Utc);
Is("due after a week, a bit early is fine", (PicturePlan.Due(six.AddDays(-7).AddMinutes(2), 7, six), PicturePlan.Due(six.AddDays(-6), 7, six), PicturePlan.Due(six.AddDays(-99), 0, six), PicturePlan.Due(null, 7, six)), (true, false, false, false));

string Svg(string s) => System.Text.Encoding.Latin1.GetString(SvgFix.WithoutOutsidePictures(System.Text.Encoding.Latin1.GetBytes(s)));
Is("a picture beside the svg goes", Svg("<svg><image width=\"1\" xlink:href=\"ta_files/A.png\" transform=\"x\">\n</image><path d=\"M0\"/><image href='b.png'/></svg>"), "<svg><path d=\"M0\"/></svg>");
Is("one inside stays", Svg("<svg><image href=\"data:image/png;base64,AA\"/><image xlink:href=\"x.png\"/></svg>"), "<svg><image href=\"data:image/png;base64,AA\"/></svg>");

Is("about one performer and nothing else", new[] { new OwnRule { Performers = ["3"], NotTags = ["9"] }, new OwnRule { Performers = ["3", "4"] }, new OwnRule { Performers = ["3"], Tags = ["1"] } }.Select(r => r.OnlyPerformer ?? "-").ToArray() is ["3", "-", "-"], true);

byte[] key = [1, 2, 3], other = [1, 2, 4];
var ticket = PictureTicket.Make(key, "Primary|stash|/scene/7/screenshot?t=1");
Is("a ticket comes back as it was", PictureTicket.Read(key, ticket), "Primary|stash|/scene/7/screenshot?t=1");
Is("it fits in an address", ticket.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'), true);
Is("another key, a changed one and nonsense are nothing", (PictureTicket.Read(other, ticket), PictureTicket.Read(key, "A" + ticket[1..]), PictureTicket.Read(key, "x.y.z"), PictureTicket.Read(key, "é.é"), PictureTicket.Read(key, null)), (null, null, null, null, null));

Console.WriteLine($"{ran - failed} of {ran} ok");
return failed == 0 ? 0 : 1;
