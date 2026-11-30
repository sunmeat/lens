# Збирання, встановлення й публікація

[English](../publishing.md) · [README](../../README.uk.md)

Виконайте перевірки випуску з кореня репозиторію за допомогою SDK з `global.json`. Для повної матриці встановіть середовища виконання .NET 8, 9, 10 і 11.

~~~sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build -c Release
dotnet test -c Release
dotnet pack -c Release -o artifacts
bash scripts/check-readme.sh
bash scripts/check-package.sh artifacts
~~~

На Windows використовуйте `./scripts/check-readme.ps1` і `./scripts/check-package.ps1 artifacts` у PowerShell. Архіви містять `Sunmeat.Lens.1.0.0.nupkg`, `Sunmeat.Lens.Roslyn.1.0.0.nupkg`, `Sunmeat.Lens.Raster.1.0.0.nupkg` і відповідні файли символів `.snupkg`. CI перевіряє метадані пакетів, усі чотири платформи, файли ліцензії й README, портативні символи, Source Link та ізольований застосунок. Для локального застосунку додайте каталог артефактів як джерело NuGet поряд із nuget.org для розв’язання сторонніх залежностей.

Після погодження налаштуйте довірену публікацію NuGet для всіх трьох ідентифікаторів пакетів, репозиторію `sunmeat/lens`, `publish.yml` і середовища `nuget`. У змінній репозиторію `NUGET_USER` задайте обліковий запис NuGet. Запустіть ручний процес із `main` і введіть підтвердження `Sunmeat.Lens`. Після індексації перевірте сторінки пакетів і відображення README. [Довірена публікація](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
