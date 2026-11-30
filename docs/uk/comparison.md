# Архітектура й споріднені інструменти

[English](../comparison.md) · [README](../../README.uk.md)

Ядро володіє незмінною моделлю для Reflection і метаданих. Додатковий пакет Roslyn перетворює символи на цю модель. Побудова графа обмежена. Компоненти сильної зв’язності визначаються двома ітеративними обходами. Після побудови відсортованих списків суміжності обхід лінійний за кількістю вузлів і ребер. Візуалізація визначає рівні успадкування, обмежені ряди й прямокутні маршрути. Автономні звіти використовують SVG і буквальні дані на боці клієнта.

| Інструмент | Призначення | Ліцензія |
| --- | --- | --- |
| NDepend | Комерційний аналіз архітектури .NET, метрики й правила запитів | [Комерційні умови](https://www.ndepend.com/purchase) |
| ArchUnitNET | Типізовані правила архітектури над збірками .NET | [Apache-2.0](https://github.com/TNG/ArchUnitNET/blob/main/LICENSE) |
| NetArchTest | Твердження про типи й залежності .NET | [MIT](https://github.com/BenMorris/NetArchTest/blob/master/LICENSE) |
| Roslyn | Компілятор C# і семантичний аналіз | [MIT](https://github.com/dotnet/roslyn/blob/main/License.txt) |
| ILSpy | Декомпіляція й перегляд збірок .NET | [MIT](https://github.com/icsharpcode/ILSpy/blob/master/LICENSE) |
| PlantUML | Текстова нотація UML і візуалізація | [LGPL-3.0 у репозиторії](https://github.com/plantuml/plantuml/blob/master/LICENSE) |
| Mermaid | Текстові діаграми й візуалізація у браузері | [MIT](https://github.com/mermaid-js/mermaid/blob/develop/LICENSE) |
| Graphviz | Формат DOT і компонування графів | [EPL-2.0](https://graphviz.org/license/) |
| DocFX | Документація API .NET і статичні сайти | [MIT](https://github.com/dotnet/docfx/blob/main/LICENSE) |
| Doxygen | Документація API різними мовами | [GPL-2.0](https://github.com/doxygen/doxygen/blob/master/LICENSE) |

Sunmeat.Lens експортує синтаксис діаграм і самостійно візуалізує SVG. Ядро не має зовнішніх залежностей від пакетів. Sunmeat.Lens.Roslyn залежить від окремого пакета Microsoft.CodeAnalysis.CSharp. Інструменти тестування й вимірювання постачаються окремо.

Sunmeat.Lens.Raster використовує додаткові пакети [Svg.Skia](https://www.nuget.org/packages/Svg.Skia/5.2.4) та [SkiaSharp](https://github.com/mono/SkiaSharp) під ліцензією MIT.
