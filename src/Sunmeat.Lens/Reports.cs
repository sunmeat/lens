using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Sunmeat.Lens;

internal static class LensReport
{
    internal static string Html(LensModel model, LensLanguage language)
    {
        var uk = language == LensLanguage.Ukrainian;
        var graph = model.DependencyGraph();
        var types = model.Types.Take(2_000).Select(type => new
        {
            id = type.Id,
            name = type.Name,
            full = type.FullName,
            space = type.Namespace,
            kind = type.Kind.ToString(),
            access = type.Access.ToString(),
            parent = type.BaseType?.Display,
            interfaces = type.Interfaces.Select(item => item.Display),
            members = type.Members.Take(100).Select(member => member.Access + " " + member.Signature),
            location = Place(type.Location)
        }).ToArray();
        var diagram = model.ToClassDiagram(UmlOptions.Minimal with { Title = uk ? "Діаграма типів" : "Type diagram", MaxNodes = 64 });
        var captions = uk
            ? new
            {
                search = "Пошук типів",
                all = "Усі простори імен",
                noTypes = "Типів не знайдено",
                members = "Члени типу",
                outgoing = "Залежності",
                incoming = "Хто використовує цей тип",
                diagram = "Діаграма",
                baseType = "Базовий тип",
                interfaces = "Інтерфейси",
                source = "Розташування",
                noEdges = "Зв’язків немає"
            }
            : new
            {
                search = "Find a type",
                all = "All namespaces",
                noTypes = "No matching types",
                members = "Members",
                outgoing = "Dependencies",
                incoming = "Dependents",
                diagram = "Diagram",
                baseType = "Base type",
                interfaces = "Interfaces",
                source = "Location",
                noEdges = "No relationships"
            };
        var payload = JsonSerializer.Serialize(new
        {
            types,
            captions,
            edges = graph.Edges.Select(edge => new { from = edge.From, to = edge.To, kind = edge.Kind.ToString() })
                .Distinct(),
        });
        var summary = new StringBuilder();
        summary.Append("<section class=\"stats\">")
            .Append(Stat(model.Types.Length, uk ? "Типи" : "Types"))
            .Append(Stat(graph.Edges.Length, uk ? "Зв’язки" : "Relationships"))
            .Append(Stat(model.Diagnostics.Length, uk ? "Діагностика" : "Diagnostics"))
            .Append(Stat(model.Metrics.Length, uk ? "Виміри" : "Measurements"))
            .Append("</section>");
        if (graph.IsPartial || types.Length != model.Types.Length)
            summary.Append("<p class=\"notice\">").Append(uk
                ? "Результат частковий. Перегляньте діагностику та межі вхідних даних."
                : "Partial result. Review the diagnostics and input scope.").Append("</p>");

        var body = new StringBuilder(summary.ToString());
        body.Append("<div class=\"workbench\"><aside class=\"panel inventory\"><h2>").Append(uk ? "Типи" : "Types")
            .Append("</h2><input id=\"query\" type=\"search\" aria-label=\"").Append(E(captions.search)).Append("\" placeholder=\"")
            .Append(E(captions.search)).Append("\"><select id=\"namespace\" aria-label=\"").Append(E(captions.all))
            .Append("\"></select><div id=\"results\" aria-live=\"polite\"></div></aside><main class=\"panel\">")
            .Append("<div class=\"toolbar\"><h2>").Append(E(captions.diagram)).Append("</h2><div>")
            .Append(Buttons(uk)).Append("</div></div><div class=\"viewport\" id=\"viewport\">").Append(diagram.ToSvg())
            .Append("</div><p class=\"legend\">").Append(uk
                ? "Порожній трикутник — успадкування або реалізація. Пунктир — реалізація чи залежність."
                : "Hollow triangle · inheritance or realization. Dashed line · realization or dependency.")
            .Append("</p><section class=\"details\" id=\"detail\"></section></main></div>");
        if (!model.Diagnostics.IsEmpty)
        {
            body.Append("<details class=\"panel secondary\" open><summary>").Append(uk ? "Діагностика" : "Diagnostics").Append("</summary><ul>");
            foreach (var item in model.Diagnostics.Take(200))
                body.Append("<li><strong>").Append(E(item.Code)).Append("</strong> ").Append(E(uk ? item.MessageUk ?? item.Message : item.Message))
                    .Append(item.Location is { } location ? " <small>" + E(Place(location)) + "</small>" : "")
                    .Append(item.Evidence is { } evidence ? " <small>" + E(evidence) + "</small>" : "").Append("</li>");
            body.Append("</ul></details>");
        }
        if (!model.Metrics.IsEmpty)
        {
            body.Append("<details class=\"panel secondary\"><summary>").Append(uk ? "Виміри" : "Measurements").Append("</summary><ul>");
            foreach (var metric in model.Metrics.Take(200))
                body.Append("<li>").Append(E(metric.Subject)).Append(" · ").Append(E(metric.Name)).Append(" · ")
                    .Append(metric.Value.ToString(CultureInfo.InvariantCulture)).Append("</li>");
            body.Append("</ul></details>");
        }
        body.Append("<script type=\"application/json\" id=\"lens-data\">").Append(payload).Append("</script>")
            .Append("<script>").Append(ExplorerScript).Append("</script>");
        return Document(uk ? "Огляд архітектури" : "Architecture explorer", uk ? "Структура коду" : "Code structure", body.ToString(), language);
    }

    internal static string ObjectHtml(LensObject result, LensLanguage language)
    {
        var uk = language == LensLanguage.Ukrainian;
        var diagram = result.ToObjectDiagram(UmlOptions.Educational with { Title = uk ? "Діаграма об’єкта" : "Object diagram", MaxNodes = 64 });
        return Document(uk ? "Огляд об’єкта" : "Object inspection", "Sunmeat.Lens",
            "<div class=\"panel viewport\">" + diagram.ToSvg() + "</div><section class=\"panel secondary\"><pre>" +
            E(result.ToText()) + "</pre></section>", language);
    }

    internal static string DiagramHtml(LensDiagram diagram) => Document(diagram.Title, "Sunmeat.Lens",
        "<div class=\"panel viewport\">" + diagram.ToSvg() + "</div>", LensLanguage.English);

    internal static string Document(string title, string subtitle, string content, LensLanguage language)
    {
        var uk = language == LensLanguage.Ukrainian;
        return "<!doctype html><html lang=\"" + (uk ? "uk" : "en") + "\"><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">" +
            "<title>" + E(title) + " | Sunmeat.Lens</title><style>" + Styles + "</style><body><div class=\"shell\">" +
            "<header><div class=\"brand\"><span class=\"mark\" aria-hidden=\"true\"></span><span>Sunmeat.Lens</span></div>" +
            "<div class=\"hero\"><div><p class=\"section-name\">" + E(subtitle) + "</p><h1>" + E(title) +
            "</h1></div><button id=\"theme\" type=\"button\">" + (uk ? "Змінити тему" : "Switch theme") + "</button></div></header>" +
            content + "</div><script>document.getElementById('theme').addEventListener('click',()=>{const r=document.documentElement;" +
            "r.dataset.theme=getComputedStyle(r).colorScheme==='dark'?'light':'dark';});</script></body></html>";
    }

    internal static string Markdown(LensModel model)
    {
        var result = new StringBuilder("# Type reference\n\n");
        result.Append("Origin: ").Append(model.Origin).Append("  \nPartial: ").Append(model.IsPartial ? "yes" : "no").Append("\n\n");
        foreach (var type in model.Types)
        {
            result.Append("## ").Append(Md(type.FullName)).Append("\n\n").Append(type.Kind).Append(" · ").Append(type.Access).Append("\n\n");
            if (type.BaseType is { } parent) result.Append("Base type: ").Append(Md(parent.Display)).Append("\n\n");
            foreach (var member in type.Members)
                result.Append("- ").Append(Md(member.Signature)).Append('\n');
            result.Append('\n');
        }
        return result.ToString();
    }

    internal static string E(string? value) => WebUtility.HtmlEncode(value ?? "");
    private static string Md(string value) => E(TextSafety.Terminal(value).Replace("\n", " ", StringComparison.Ordinal))
        .Replace("`", "&#96;", StringComparison.Ordinal).Replace("[", "&#91;", StringComparison.Ordinal)
        .Replace("*", "&#42;", StringComparison.Ordinal).Replace("_", "&#95;", StringComparison.Ordinal);
    private static string? Place(LensLocation? location) => location is null ? null :
        FormattableString.Invariant($"{location.Path}:{location.Line}:{location.Column}");
    private static string Stat(int value, string label) => "<div class=\"stat\"><strong>" +
        value.ToString(CultureInfo.InvariantCulture) + "</strong><span>" + E(label) + "</span></div>";

    private static string Buttons(bool uk) =>
        "<button type=\"button\" id=\"smaller\" aria-label=\"" + (uk ? "Зменшити" : "Zoom out") + "\">−</button>" +
        "<button type=\"button\" id=\"larger\" aria-label=\"" + (uk ? "Збільшити" : "Zoom in") + "\">+</button>" +
        "<button type=\"button\" id=\"reset\">" + (uk ? "Скинути" : "Reset") + "</button>";

    private const string Styles = """
        :root{color-scheme:light;--bg:#f2f5fb;--surface:#fff;--ink:#17233d;--soft:#4d5e7d;--line:#dce3f1;--accent:#4249b4;--tint:#e9edff}
        @media(prefers-color-scheme:dark){:root:not([data-theme]){color-scheme:dark;--bg:#101625;--surface:#192238;--ink:#f0f4ff;--soft:#bbc7df;--line:#35405c;--accent:#b4bcff;--tint:#2d375b}}
        :root[data-theme=dark]{color-scheme:dark;--bg:#101625;--surface:#192238;--ink:#f0f4ff;--soft:#bbc7df;--line:#35405c;--accent:#b4bcff;--tint:#2d375b}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:15px/1.55 system-ui,sans-serif}
        .shell{width:min(1480px,calc(100% - 56px));margin:auto;padding:30px 0 60px}
        .brand{display:flex;gap:11px;align-items:center;font-weight:730;letter-spacing:-.02em}
        .mark{width:21px;height:21px;border:2px solid var(--accent);border-radius:8px;transform:rotate(-16deg);box-shadow:inset 0 0 0 4px var(--tint)}
        .hero{display:flex;align-items:end;justify-content:space-between;gap:12px;padding:36px 0 24px}
        .section-name{margin:0 0 4px;color:var(--accent);font-weight:650;font-size:12px}
        h1{font-size:clamp(29px,4vw,54px);line-height:1.09;letter-spacing:-.045em;margin:0}
        h2,h3{line-height:1.24;letter-spacing:-.02em;margin:0 0 12px}h2{font-size:18px}h3{font-size:16px}
        button,input,select{font:inherit;color:inherit;background:var(--surface);border:1px solid var(--line);border-radius:8px;padding:7px 10px}
        button{cursor:pointer}button:hover,button[aria-current=true]{background:var(--tint);color:var(--accent)}
        button:focus-visible,input:focus-visible,select:focus-visible,svg [data-node]:focus-visible{outline:2px solid var(--accent);outline-offset:2px}
        .stats{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;margin:0 0 16px}
        .stat,.panel{min-width:0;background:var(--surface);border:1px solid var(--line);border-radius:14px}
        .stat{padding:13px 16px}.stat strong{display:block;font-size:27px;line-height:1.2}.stat span{color:var(--soft);font-size:13px}
        .workbench{display:grid;grid-template-columns:260px minmax(0,1fr);gap:16px;align-items:start}
        .inventory{padding:16px}.inventory input,.inventory select{display:block;width:100%;margin:0 0 8px}
        #results{max-height:620px;overflow:auto;display:grid;gap:4px}.type{display:block;width:100%;text-align:left;overflow-wrap:anywhere}
        .type small{display:block;color:var(--soft);font-size:11px}.toolbar{display:flex;align-items:center;justify-content:space-between;padding:13px 16px}
        .toolbar h2{margin:0}.toolbar button{margin-inline-start:4px}
        .viewport{overflow:auto;max-height:540px;background:#f4f6fd;overscroll-behavior:contain}
        .viewport svg{display:block;min-width:340px;transform-origin:0 0}
        svg [data-node]{cursor:pointer}svg [data-node][aria-current=true]>rect:first-of-type{stroke:#4c52cc;stroke-width:3}
        .legend,.notice{color:var(--soft);font-size:13px;padding:9px 16px;margin:0}.notice{border-left:3px solid var(--accent);margin-bottom:12px}
        .details{padding:16px;min-height:125px;border-top:1px solid var(--line);overflow-wrap:anywhere}.details ul{padding-inline-start:20px}
        .details p{margin:8px 0}.details .neighbors button{margin:4px 4px 0 0}.secondary{margin-top:16px;padding:14px 17px}
        summary{font-weight:690;cursor:pointer}small{color:var(--soft)}pre{white-space:pre-wrap;overflow-wrap:anywhere}
        table{border-collapse:collapse;width:100%}th,td{text-align:start;border-bottom:1px solid var(--line);padding:9px}
        @media(max-width:670px){.shell{width:calc(100% - 24px);padding-top:16px}.workbench{grid-template-columns:minmax(0,1fr)}.stats{grid-template-columns:repeat(2,1fr)}#results{max-height:210px}.hero{align-items:start;padding:24px 0 16px}}
        """;

    private const string ExplorerScript = """
        'use strict';
        const data=JSON.parse(document.getElementById('lens-data').textContent);
        const byId=new Map(data.types.map(t=>[t.id,t]));
        const outgoing=new Map(),incoming=new Map();
        for(const e of data.edges){if(!outgoing.has(e.from))outgoing.set(e.from,[]);outgoing.get(e.from).push(e);
          if(!incoming.has(e.to))incoming.set(e.to,[]);incoming.get(e.to).push(e);}
        const result=document.getElementById('results'),detail=document.getElementById('detail'),query=document.getElementById('query');
        const namespace=document.getElementById('namespace'),viewport=document.getElementById('viewport'),svg=viewport.querySelector('svg');
        const svgNodes=new Map([...svg.querySelectorAll('[data-node]')].map(n=>[n.dataset.node,n]));
        const make=(tag,text)=>{const node=document.createElement(tag);node.textContent=text;return node;};
        const button=(text,action)=>{const node=make('button',text);node.type='button';node.addEventListener('click',action);return node;};
        const option=(label,value)=>{const o=make('option',label);o.value=value;namespace.append(o);};
        option(data.captions.all,'*'); for(const space of [...new Set(data.types.map(t=>t.space))].sort()) option(space||'∅',space);
        let selected=null,scale=1;
        const width=Number(svg.getAttribute('width')),height=Number(svg.getAttribute('height'));
        function zoom(next){scale=Math.max(.45,Math.min(2.5,next));svg.style.width=(width*scale)+'px';svg.style.height=(height*scale)+'px';}
        function select(id){
          const t=byId.get(id);if(!t)return;selected=id;
          for(const [key,node] of svgNodes)node.setAttribute('aria-current',key===id);
          detail.replaceChildren(make('h3',t.full),make('p',t.kind+' · '+t.access));
          if(t.parent)detail.append(make('p',data.captions.baseType+' · '+t.parent));
          if(t.interfaces.length)detail.append(make('p',data.captions.interfaces+' · '+t.interfaces.join(', ')));
          if(t.location)detail.append(make('p',data.captions.source+' · '+t.location));
          if(t.members.length){detail.append(make('h3',data.captions.members));const list=make('ul','');for(const m of t.members)list.append(make('li',m));detail.append(list);}
          for(const [label,edges,direction] of [[data.captions.outgoing,outgoing.get(id)||[],'to'],[data.captions.incoming,incoming.get(id)||[],'from']]){
            const section=make('p',label+' · ');section.className='neighbors';
            const neighbors=[...new Map(edges.map(e=>[e[direction],e])).values()];
            for(const e of neighbors.slice(0,40))section.append(button((byId.get(e[direction])?.name||e[direction])+' · '+e.kind,()=>select(e[direction])));
            if(!neighbors.length)section.append(document.createTextNode(data.captions.noEdges));
            detail.append(section);
          }
          for(const node of result.children)node.setAttribute('aria-current',node.dataset.key===id);
        }
        function filter(){
          const needle=query.value.trim().toLowerCase(),matches=data.types.filter(t=>
            (namespace.value==='*'||namespace.value===t.space)&&(!needle||t.full.toLowerCase().includes(needle)));
          result.replaceChildren();
          for(const t of matches.slice(0,200)){const node=button(t.name,()=>select(t.id));node.className='type';node.dataset.key=t.id;
            node.setAttribute('aria-current',t.id===selected);node.append(make('small',t.space||t.kind));result.append(node);}
          if(!matches.length)result.append(make('p',data.captions.noTypes));
          else if(matches.length>200)result.append(make('p','200 / '+matches.length));
        }
        for(const [id,node] of svgNodes){node.addEventListener('click',()=>select(id));
          node.addEventListener('keydown',e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();select(id);}});}
        query.addEventListener('input',filter);namespace.addEventListener('change',filter);
        document.getElementById('larger').addEventListener('click',()=>zoom(scale*1.2));
        document.getElementById('smaller').addEventListener('click',()=>zoom(scale/1.2));
        const fit=()=>zoom(Math.min(1,viewport.clientWidth/width));
        document.getElementById('reset').addEventListener('click',()=>{fit();viewport.scrollTo(0,0);});
        filter();fit();if(data.types.length)select(data.types[0].id);
        """;
}
