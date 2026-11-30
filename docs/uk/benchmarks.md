# Вимірювання BenchmarkDotNet

[English](../benchmarks.md) · [README](../../README.uk.md)

Набір вимірює аналіз типів CLR, графи об’єктів, метадані PE, графи залежностей, SVG і аналіз вихідного коду Roslyn. Кожне навантаження використовує невеликий тестовий приклад. Порівнюйте вимірювання лише для однакового навантаження, середовища .NET та обладнання. Процес CI публікує повні звіти й відомості про середовище. [Процес вимірювань](https://github.com/sunmeat/lens/actions/workflows/benchmarks.yml)

~~~sh
dotnet run -c Release --project benchmarks/Sunmeat.Lens.Benchmarks -- --filter '*LensBenchmarks*' --job short
~~~
