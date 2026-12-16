![Логотип Sunmeat.Lens](https://raw.githubusercontent.com/sunmeat/lens/main/docs/lens.png)

# Sunmeat.Lens

**See beyond the code.**

Досліджуйте типи й збірки .NET, створюйте UML і переглядайте залежності в інтерактивному автономному звіті. Lens має компактне ядро Reflection і додатковий аналіз C# через Roslyn.

[![NuGet](https://img.shields.io/nuget/v/Sunmeat.Lens?label=NuGet)](https://www.nuget.org/packages/Sunmeat.Lens)
[![CI](https://github.com/sunmeat/lens/actions/workflows/ci.yml/badge.svg)](https://github.com/sunmeat/lens/actions/workflows/ci.yml)
[![MIT](https://img.shields.io/badge/license-MIT-blue)](https://github.com/sunmeat/lens/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%20%7C%2011-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Підтримати розробку](https://img.shields.io/badge/Support_development-EA4AAA?logo=githubsponsors&logoColor=white)](https://sunmeat.dev/support)

[English](https://github.com/sunmeat/lens/blob/main/README.md)

## Встановлення

Поточна опублікована версія — **1.0.0**. Основний пакет і додаткові пакети Roslyn та Raster доступні на NuGet. Додатковий пакет Roslyn аналізує файли, проєкти й рішення C#. Пакет Raster експортує PNG і JPEG.

```shell
dotnet add package Sunmeat.Lens --version 1.0.0
dotnet add package Sunmeat.Lens.Roslyn --version 1.0.0
dotnet add package Sunmeat.Lens.Raster --version 1.0.0
```

Усі три пакети орієнтовані на .NET 8, 9, 10 і 11. [Сумісність](https://github.com/sunmeat/lens/blob/main/docs/uk/compatibility.md) · [Збирання й публікація](https://github.com/sunmeat/lens/blob/main/docs/uk/publishing.md)

## Швидкий старт

```csharp
using Sunmeat.Lens;

var type = Lens.Inspect<Person>();
Console.WriteLine(type.ToText());

var person = new Person { Name = "Olena", Age = 29 };
var reader = Lens.Create(new LensOptions { ReadPropertyValues = true });
reader.Inspect(person).SaveJson("person.json");
Lens.Uml<Person>().WithTheme(LensTheme.Blueprint).Save("person.svg");

public sealed class Person
{
    public string Name { get; init; } = "";
    public int Age { get; init; }
}
```

Аналіз типу читає оголошені члени, обмеження узагальнень і дані атрибутів. Структурний аналіз об’єкта читає поля екземпляра та обмежені стандартні колекції. Увімкніть читання гетерів для довірених об’єктів.

## Дослідження збірки

```csharp
using Sunmeat.Lens;

var assembly = Lens.AnalyzeAssembly(typeof(LensOptions).Assembly.Location);
assembly.ToClassDiagram(UmlOptions.Minimal).Save("classes.svg");
assembly.PublicApi().Save("api.json");
```

Аналізатор PE отримує ідентифікатори збірок, посилання, ресурси, сигнатури та публічний API. Він читає ціль як файл і подає зовнішні посилання за ідентифікаторами.

## Аналіз C# й архітектури

```csharp
using Sunmeat.Lens;
using Sunmeat.Lens.Roslyn;

var model = LensSource.AnalyzeSource("""
    namespace Contracts { public interface IClock { int Tick(); } }
    namespace App { public record Consumer(Contracts.IClock Clock); }
    """);

model.SaveHtml("architecture.html", LensLanguage.Ukrainian);
model.SaveMarkdown("types.md");

var rules = new LensRules().ForbidDependency("Contracts", "App").RequireAcyclicNamespaces();
Console.WriteLine(rules.Evaluate(model).Passed);

var rubric = new LensCurriculum(new("interfaces"), new("execution"));
rubric.Evaluate(model).SaveHtml("review.html", LensLanguage.Ukrainian);
```

Модуль Roslyn читає вихідний код, типові SDK-проєкти й рішення .sln або .slnx. Він фіксує діагностику компілятора, розташування, розв’язані виклики й метрики коду. Аналіз проєкту читає декларації XML без запуску MSBuild.

## Діаграми і звіти

Створюйте діаграми класів, об’єктів, просторів імен і компонентів за явним відображенням. Експортуйте SVG, PlantUML, Mermaid, DOT, JSON, Markdown, HTML, GraphML або DGML. Виберіть одну з 14 палітр SVG або задайте власні кольори.

![Діаграма класів UML, створена Lens](https://raw.githubusercontent.com/sunmeat/lens/main/docs/screenshots/class-diagram.png)

Англійські й українські звіти про архітектуру підтримують пошук типів, фільтрацію за простором імен, вибір вузлів, переходи за зв’язками, масштабування і світлий або темний вигляд.

![Автономний звіт із вибраним типом](https://raw.githubusercontent.com/sunmeat/lens/main/docs/screenshots/architecture-report.png)

## Діаграми з C# у PNG і JPEG та створення проєктів із JSON

**Створюйте UML-діаграми класів із файлів C# і зберігайте їх у PNG без втрат, JPEG високої якості або JSON.** Растровий експорт використовує ту саму геометрію, теми й перенесення довгих сигнатур, що й SVG. Типовий масштаб — 3×, типова якість JPEG — 96 зі 100.

**Створюйте новий проєкт C# із файлу `.lens.json`.** Версійований формат підтримує повний текст вихідних файлів і декларативні шаблони класів. Генератор створює `.csproj` та файли `.cs` у новому каталозі. `classes.diagram.json` містить вузли та зв’язки для візуалізації.

```csharp
using Sunmeat.Lens;
using Sunmeat.Lens.Raster;
using Sunmeat.Lens.Roslyn;

var input = Directory.CreateTempSubdirectory("lens-csharp-");
var file = Path.Combine(input.FullName, "Orders.cs");
File.WriteAllText(file, """
    public interface IOrder { string Number { get; } }
    public sealed record Order(string Number) : IOrder;
    """);

var blueprint = LensProjectBlueprint.FromFiles("Orders", [file]);
var diagram = blueprint.Analyze().ToClassDiagram(new UmlOptions { Theme = LensTheme.Blueprint });
diagram.SavePng("classes.png", new LensRasterOptions { Scale = 4 });
diagram.SaveJpeg("classes.jpg", new LensRasterOptions { Scale = 4, JpegQuality = 97 });
diagram.Save("classes.diagram.json");

blueprint.SaveJson("project.lens.json");
var project = LensProjectBlueprint.LoadJson("project.lens.json").GenerateProject("RecreatedOrders");
Console.WriteLine(project);
```

[Схема JSON](https://github.com/sunmeat/lens/blob/main/docs/project-blueprint.schema.json) · [Готовий шаблон](https://github.com/sunmeat/lens/blob/main/examples/BlueprintDemo/gallery.lens.json) · [API та приклади](https://github.com/sunmeat/lens/blob/main/docs/uk/blueprints.md)

## Правила, сумісність і навчання

Перевіряйте межі просторів імен і цикли. Переглядайте ознаки великих інтерфейсів, зв’язаності просторів імен та кандидатів на Strategy і Factory Method. Порівнюйте знімки публічного API, вивчайте метрики й оцінюйте критерії без запуску аналізованого застосунку.

## Playground і документація

```shell
dotnet run -c Release --project examples/LensPlayground -- --demo artifacts/demo
```

Запустіть без аргументів, щоб дослідити власні збірки та проєкти в інтерактивному консольному прикладі.

[API й формати](https://github.com/sunmeat/lens/blob/main/docs/uk/usage.md) · [Ліміти й приватність](https://github.com/sunmeat/lens/blob/main/docs/uk/security.md) · [Порівняння інструментів](https://github.com/sunmeat/lens/blob/main/docs/uk/comparison.md) · [Вимірювання](https://github.com/sunmeat/lens/blob/main/docs/uk/benchmarks.md) · [Дорожня карта](https://github.com/sunmeat/lens/blob/main/docs/uk/roadmap.md)

## Екосистема Sunmeat

Незалежні бібліотеки .NET зі спільною філософією: простий API, модульність і відкритий код.

| Бібліотека | Призначення | NuGet / Статус |
| --- | --- | --- |
| [Sunmeat.Prism](https://github.com/sunmeat/prism) | Серіалізація та перетворення форматів | [NuGet](https://www.nuget.org/packages/Sunmeat.Prism) |
| [Sunmeat.Pulse](https://github.com/sunmeat/pulse) | Структуроване логування | [NuGet](https://www.nuget.org/packages/Sunmeat.Pulse) |
| [Sunmeat.Nexus](https://github.com/sunmeat/nexus) | HTTP-запити та взаємодія з API | [NuGet](https://www.nuget.org/packages/Sunmeat.Nexus) |
| [Sunmeat.Lens](https://github.com/sunmeat/lens) **(цей проєкт)** | Аналіз коду та візуалізація архітектури | [NuGet](https://www.nuget.org/packages/Sunmeat.Lens) · [Roslyn](https://www.nuget.org/packages/Sunmeat.Lens.Roslyn) · [Raster](https://www.nuget.org/packages/Sunmeat.Lens.Raster) |
| [Sunmeat.Guard](https://github.com/sunmeat/guard) | Валідація та перевірка аргументів | [NuGet](https://www.nuget.org/packages/Sunmeat.Guard) |
| [Sunmeat.Diff](https://github.com/sunmeat/diff) | Порівняння даних і патчі | [NuGet](https://www.nuget.org/packages/Sunmeat.Diff) |
| [Sunmeat.Morph](https://github.com/sunmeat/morph) | Зіставлення та перетворення об’єктів | [NuGet](https://www.nuget.org/packages/Sunmeat.Morph) |
| [Sunmeat.Forge](https://github.com/sunmeat/forge) | Синтетичні та тестові дані | [NuGet](https://www.nuget.org/packages/Sunmeat.Forge) |
| [Sunmeat.Signal](https://github.com/sunmeat/signal) | Багатоканальні сповіщення | [NuGet](https://www.nuget.org/packages/Sunmeat.Signal) · [Extensions.DependencyInjection](https://www.nuget.org/packages/Sunmeat.Signal.Extensions.DependencyInjection) |
| [Sunmeat.Vault](https://github.com/sunmeat/vault) | Криптографія та зберігання секретів | [NuGet](https://www.nuget.org/packages/Sunmeat.Vault) |
| [Sunmeat.Portal](https://github.com/sunmeat/portal) | Файлові системи, сховища та резервні копії | [NuGet](https://www.nuget.org/packages/Sunmeat.Portal/) |
| [Sunmeat.Scribe](https://github.com/sunmeat/scribe) | Створення та обробка документів | [NuGet 1.0.0](https://www.nuget.org/packages/Sunmeat.Scribe/1.0.0) |
| [Sunmeat.Flux](https://github.com/sunmeat/flux) | Внутрішньопроцесний Mediator, CQRS та Event Bus | [NuGet 1.0.0](https://www.nuget.org/packages/Sunmeat.Flux/) |
| [Sunmeat.Synapse](https://github.com/sunmeat/synapse) | Єдиний API для хмарних і локальних ШІ-моделей, маршрутизація та контроль витрат | [NuGet 1.0.0](https://www.nuget.org/packages/Sunmeat.Synapse/) |

[Усі опубліковані пакети](https://www.nuget.org/profiles/sunmeat) · [Сайт екосистеми](https://sunmeat.dev/dotnet)


---

## ❤️ Підтримайте проєкт

Sunmeat.Lens — безкоштовна бібліотека з відкритим кодом. Добровільна підтримка допомагає розвивати бібліотеку, документацію та приклади.

[![Підтримати розробку](https://img.shields.io/badge/Support_development-EA4AAA?style=for-the-badge&logo=githubsponsors&logoColor=white)](https://sunmeat.dev/support)
[![Patreon](https://img.shields.io/badge/Patreon-000000?style=for-the-badge&logo=patreon&logoColor=white)](https://www.patreon.com/sunmeat)
[![Monobank](https://img.shields.io/badge/Monobank-181717?style=for-the-badge&logoColor=white)](https://send.monobank.ua/2YRyvEGWAn)
[![Зірка на GitHub](https://img.shields.io/badge/Star_on_GitHub-181717?style=for-the-badge&logo=github&logoColor=white)](https://github.com/sunmeat/lens)
[![Сайт розробника](https://img.shields.io/badge/sunmeat.dev-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://sunmeat.dev/)

## Ліцензія

[MIT](https://github.com/sunmeat/lens/blob/main/LICENSE). Авторські права © 2026 Олександр Загоруйко · sunmeat.dev.

---

**Створено з допитливістю. Відкрито для спільноти.**

