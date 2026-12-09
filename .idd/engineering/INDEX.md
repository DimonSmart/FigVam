# Engineering Rules Index

This index is a compact discovery projection for current Engineering Rules. Full rule documents are normative.

The `Rule` column contains stable `ENG-NNNN` identifiers only. Resolve each ID to exactly one current `.idd/engineering/ENG-NNNN.rule-*.md` file.

Next ID: ENG-0018

| Rule | Applicability | Applies when | Summary |
| --- | --- | --- | --- |
| ENG-0001 | Always | Every implementation task | Серверный стек и модульный монолит |
| ENG-0002 | Always | Every implementation task | Границы домена и приложения |
| ENG-0003 | Conditional | Изменение возможностей профиля | Единый реестр переносимых возможностей |
| ENG-0004 | Conditional | Обработка команд и сохранение | Единый обработчик и durable journal |
| ENG-0005 | Conditional | Компоновка и её применение | Общий чистый эталонный движок |
| ENG-0006 | Conditional | Разработка и сопровождение демонстрируемых браузерных UI-тестов | Деморежим поверх того же E2E-сценария без влияния на CI |
| ENG-0007 | Conditional | Разработка и сопровождение frontend FigVam | TypeScript, React, Vite, Base UI и типизированные API-контракты |
| ENG-0008 | Conditional | Создание и изменение автоматизированных тестов | Проверять поведение и обязательные возможности, допуская совместимые расширения |
| ENG-0009 | Conditional | Чтение документа, навигация, слои, компоновка и связанные кеши | Масштабируемая навигация и ограниченные кеши |
| ENG-0010 | Always | Every implementation task | Пользовательские SVG отображаются только через HTML img |
| ENG-0011 | Conditional | Модель документа, команды, история, валидация и хранение | Масштабируемые мутации документа |
| ENG-0012 | Conditional | Изменение MCP-инструментов и серверных возможностей | Единый источник схем, метаданных и поддерживаемых значений MCP |
| ENG-0013 | Conditional | Изменение интерактивности, Preview, Replay и захвата | Единый инкрементальный движок Preview |
| ENG-0014 | Conditional | Жизненный цикл документа, команды, подписки и кеши | Единый Workspace и инкрементальная синхронизация |
| ENG-0015 | Conditional | Серверный импорт внешних ресурсов | Единый ограниченный загрузчик с защитой от SSRF |
| ENG-0016 | Conditional | Форматы хранения, снимков, событий и Portable UI Profile | Независимые версии; без миграций до production |
| ENG-0017 | Conditional | Изменение команд, событий, истории, пакетного исполнения и адаптеров редактирования | Unified Command Registry & Event Application |
