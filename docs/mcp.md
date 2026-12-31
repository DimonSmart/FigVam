# FigVam MCP

## Подключение

1. Запустите FigVam и войдите в аккаунт. На главной странице выберите **MCP-доступ** (открывать документ не нужно).
2. Включите доступ и выберите до восьми документов, в которых вы Owner или Editor. Можно оставить список пустым: `create_document` создаст первый документ и автоматически добавит его в список.
3. Для прямого подключения создайте именованный API-токен. Скопируйте конфигурацию клиента или URL и токен. Токен показывается один раз, срок действия — 90 дней; не отправляйте его в чат, Git или журнал.
4. Используйте Streamable HTTP и заголовок Authorization: Bearer. Пример:

```json
{"mcpServers":{"figvam":{"type":"http","url":"https://figvam.example/mcp","headers":{"Authorization":"Bearer <MCP_TOKEN>"}}}}
```

Локальные режимы Local/Test могут определять endpoint по единственному loopback-адресу Kestrel. Для хостинга задайте `Mcp__PublicEndpoint=https://figvam.example/mcp` и HTTPS. Не используйте Host из входящего запроса для построения конфигурации.

Все подключения пользователя используют один список документов. Отдельный токен можно отозвать в списке подключений; отключение MCP отзывает все подключения, не удаляя список документов. Повторное включение не восстанавливает старые токены. Публичные подключения переживают перезапуск, в базе сохраняются только хеши API-токенов. Токен не подходит для REST API. Потеря прав отзывает доступ к соответствующему документу. Сервер рассчитан на один экземпляр приложения; для нескольких процессов нужна общая координация отзыва.

## Публичный OAuth (ChatGPT и другие OAuth-клиенты)

Туннель на хостинге не требуется. При публикации Aspire OAuth автоматически включается, а отдельные ключи подписи и шифрования создаются один раз в защищённом каталоге `.mcp-oauth-keys` постоянного тома данных. Сохраняйте это хранилище вместе с базой OAuth; не копируйте ключи в Git или логи. Сертификаты действуют пять лет; их замена требует плановой переавторизации либо настройки смены ключей до истечения срока.

**ChatGPT:** включите MCP-доступ в FigVam, в ChatGPT создайте удалённый MCP plugin с URL `https://figvam.example/mcp` и типом авторизации **OAuth**. Выберите автоматическое обнаружение клиента (CIMD), если доступен выбор. Client ID и secret вручную не требуются. Войдите в FigVam и подтвердите разрешение. Сервер проверяет документ метаданных по фиксированному адресу ChatGPT, разрешает только его стабильный redirect URI и публичного клиента с PKCE S256. Произвольные URL метаданных и динамическая регистрация DCR не поддерживаются.

При самостоятельном запуске вне Aspire задайте:

```text
Mcp__PublicEndpoint=https://figvam.example/mcp
Mcp__OAuth__Enabled=true
Mcp__OAuth__UseStorageCertificates=true
Mcp__OAuth__ChatGptCimdEnabled=true
```

Другие OAuth-клиенты по-прежнему можно зарегистрировать через `Mcp__OAuth__Clients__0__ClientId`, `Name`, `RedirectUris__0` и необязательный `ClientSecret`. Для собственных сертификатов вместо `UseStorageCertificates` укажите `SigningCertificatePath`, `SigningCertificatePassword`, `EncryptionCertificatePath`, `EncryptionCertificatePassword` в разделе `Mcp__OAuth__`. Храните их в защищённом постоянном хранилище. TLS может завершаться на доверенном reverse proxy, передающем исходную схему HTTPS.

Discovery: `/.well-known/oauth-protected-resource/mcp`, `/.well-known/oauth-authorization-server`; ресурс — точный URL /mcp. OAuth access token действует 15 минут, refresh token — 30 дней. Выбор документов меняется без повторной авторизации; индивидуальный или общий отзыв сразу прекращает новые операции и продление токена. Публикация проверяет доступность discovery через публичный HTTPS-адрес.

## ChatGPT через OpenAI Secure MCP Tunnel (локальный Aspire)

Один раз создайте приватный туннель в [OpenAI Platform](https://platform.openai.com/settings/organization/tunnels),
разрешите только своё ChatGPT workspace, скачайте актуальный [tunnel-client](https://github.com/openai/tunnel-client/releases/latest)
и создайте Runtime API key с Tunnels Read + Use (не admin key). Не запускайте несколько клиентов с одним Tunnel ID.
AppHost автоматически задаёт `HEALTH_LISTEN_ADDR=127.0.0.1:0`: встроенный HTTP-сервер диагностики tunnel-client получает свободный локальный порт вместо фиксированного 8080.

Из корня репозитория (PowerShell 7):

```powershell
dotnet user-secrets set "McpTunnel:TunnelId" "tunnel_..." --project src/FigVam.AppHost
dotnet user-secrets set "McpTunnel:Executable" "C:\Tools\tunnel-client.exe" --project src/FigVam.AppHost
$apiKey = Read-Host "OpenAI tunnel runtime API key" -MaskInput
dotnet user-secrets set "Parameters:openai-tunnel-api-key" $apiKey --project src/FigVam.AppHost
Remove-Variable apiKey
aspire run
```

Если клиент в PATH, параметр Executable можно опустить. User Secrets — локальное хранилище
разработчика, не защищённое хранилище production-секретов. Не добавляйте ключ в Git или командный файл.
Туннель не регистрируется без TunnelId. В Dashboard появится ресурс **mcp-tunnel** в состоянии
ожидания ручного запуска. Нажмите Start; Stop/Restart и логи доступны там же.
AppHost сам подставляет актуальный HTTP loopback endpoint FigVam с путём /mcp
(оба стандартных launch profile содержат HTTP endpoint); браузер может использовать HTTPS.
Это не отключает проверку TLS для внешнего соединения клиента с OpenAI.
При необходимости прямой доверенный MCP URL переопределяется параметром Mcp:PublicEndpoint в AppHost.
Не публикуйте HTTP endpoint или весь локальный сервер через публичный reverse proxy.

В ChatGPT один раз создайте приватный custom MCP plugin: Connection = Tunnel, выберите
FigVam, Authentication = No authentication, затем установите его. Служебный ключ добавляет сам
tunnel-client, а не ChatGPT; в плагине не надо вводить ни API key, ни ключ документа.
Статические схемы инструментов доступны для регистрации ещё до разрешения документа.
Без разрешения каждый tools/call отклоняется с MCP_TUNNEL_ACCESS_REQUIRED.

На главной странице FigVam откройте **MCP-доступ**, включите общий доступ и нажмите «Подключить локальный туннель ChatGPT». Туннель использует тот же список разрешённых документов, что и прямые клиенты. Разрешение одного пользователя нельзя перехватить другим. Служебный ключ не авторизует REST, не выдаёт разрешения и не сохраняется в файлах. Туннель недоступен в Production; после перезапуска локальное подключение нужно подтвердить вновь. Публичные подключения при этом сохраняются. Stop/Restart транспортного процесса независимы от пользовательских разрешений.

### Проверка локальной интеграции

1. Без TunnelId AppHost запускается как раньше. При его наличии запустите ресурс вручную.
2. До подключения пользователя tools/list доступен, tools/call возвращает MCP_TUNNEL_ACCESS_REQUIRED.
3. Включите MCP на главной странице и подключите туннель даже без документов. Создайте документ через MCP, убедитесь в его появлении в каталоге и списке разрешений.
4. Измените список документов; следующий запрос использует новые ограничения. Отзовите локальное подключение; следующий tools/call отклоняется.
5. Перезапустите сервер: локальное подключение требует повторного подтверждения, прямые действующие подключения сохраняются.

## Инструменты

`list_commands` обнаруживает опубликованные инструменты и пакетные команды, включая управление документом и историю; используйте `search`, `category`, `mutationsOnly=true`, offset/limit. Совпадения в имени идут перед совпадениями в описании; длинные описания сокращены, полный контракт доступен по запросу. `get_command_schema` понимает имя любой опубликованной операции. Статические discovery-инструменты доступны с активной авторизацией даже до создания первого документа. Ошибки привязки аргументов сообщают propertyPath, expected и actual без исходных секретных значений.


JSON передаётся только один раз в structuredContent. Если клиент требует текст, передайте `responseFormat:"text"`; оба представления одновременно не выдаются. Изображения сохраняются в любом режиме. `get_screen_layout` по умолчанию возвращает только bounds; для renderNodes/overrides укажите `includeRenderNodes:true`. Для подробного дерева используйте limit/offset и propertyNames. Большой Dataset читается `get_dataset_fixture(datasetId, path="/products", offset=0, limit=20, fields=["name","price"])`; `full=true` возвращает исходный fixtureJson. В Inspection одинаковые actions/availableActions не дублируются, runtimeAddress сохраняет дополнительный контекст составных/повторяемых узлов; для обычного узла достаточны occurrenceId, role и surfaceId.


`tools/list` публикует компактные схемы сложных аргументов. `get_tool_schema(name, full=true)` возвращает точную схему одного инструмента; для команд следует использовать `get_command_schema(command, detail="full")`, в том числе пакетные аргументы. `get_behavior_schema()` по умолчанию выдаёт обзор, а `get_behavior_schema(section="actions", kind="navigate")` — контракт одного действия. `detail="full"` раскрывает вложенные типы. Сокращение описаний не меняет серверную валидацию.


### Небольшие языковые модели

Для контекста 8–16K при наличии фильтра инструментов в клиенте рекомендуется начинать с 18 операций: `list_documents`, `create_document`, `get_document`, `list_screens`, `get_screen_tree`, `get_node`, `list_node_types`, `get_node_schema`, `list_commands`, `get_command_schema`, `execute_batch`, `create_page`, `create_screen`, `create_node`, `set_node_properties`, `move_node`, `delete_node`, `render_screen`. Остальные инструменты подключаются по необходимости; discovery и пакетные команды того же MCP-сервера остаются доступны. Сам сервер не скрывает инструменты автоматически.

Регрессионные тесты на реальном MCP ограничивают полный каталог 150 KiB, базовый набор 20 KiB (ориентир 3–4 тыс. токенов), обычное дерево и геометрию по 25 узлов 6 KiB, Summary Preview 2 KiB, Inspection 6 KiB и выборку 20 строк Dataset 2 KiB. Это бюджеты тестовых примеров, а не новый лимит размера документа или обрезка ответа. Токенизация зависит от модели.

Редактирование и восстановление: `rename_document`, `delete_page`, `restore_version` (ID из `list_document_versions`).
Стили TextStyle/BorderStyle: `list_styles` (поиск или styleId), `get_style_usages`, `upsert_style`, `delete_style`. Варианты экрана: `list_screen_variants(screenId, variantId?)` возвращает сохранённые переопределения; их меняют существующие команды variant.
`import_design_tokens` использует тот же атомарный импорт DTCG Light/Dark, что редактор. `list_dataset_connectors` выдаёт только разрешённые ID; `set_dataset_connector` и `remove_dataset_connector` не загружают удалённые данные. `get_storage_usage` доступен на уровне аккаунта, включая пустой каталог. `get_asset_preview` возвращает PNG-превью изображения (16–512 px), без изменения документа и без выдачи исходного файла.


Ресурсы документа: `list_assets`, `get_asset_info`, `upload_asset`.

Виртуальные папки токенов и изображений: `get_resource_folders(kind, revision?)` читает дерево и явно сохранённые пути; `edit_resource_folders(kind, action, expectedRevision, source?, destination?, resourceIds?, promote?, commandId?)` атомарно изменяет их. `kind`: `tokens` или `images`; `action`: `create`, `rename`, `move-folder`, `delete`, `move-resources`. Пути папок используют `/`, пустой путь означает корень; `rename` принимает полный новый путь в прежнем родителе, `move-folder` — путь целевого родителя. Удаление непустой папки требует `promote: true` и сохраняет ресурсы. Идентификаторы ресурсов не меняются. Операция самостоятельная, одна ревизия и запись Undo/Redo; конфликт отклоняется целиком.


- `list_assets` возвращает метаданные ресурсов и `supportedContentTypes`, `maxAssetBytes`, `maxEncodedAssetLength`. Можно указать `revision` или `versionId`.
- `get_asset_info` принимает `assetId` и необязательный селектор ревизии/версии. Для исходного файла (изображение или загруженный шрифт) передайте `{"assetId":"UUID","download":true}`: ответ содержит прежние метаданные, `downloadUrl` и `downloadExpiresAt`. Скачайте URL обычным HTTP GET, сохраните файл и сверяйте `asset.sha256`. Это отдельный бинарный ответ, не Base64 в контексте модели. Ссылка действует 10 минут, привязана к выбранному ресурсу и снимку, аннулируется при отзыве доступа; не публикуйте её. Для шрифтов CDN используйте уже сохранённый внешний URL из `list_assets.fonts`. `get_asset_preview` по-прежнему предназначен для миниатюр. URL строится по настроенному `Mcp:PublicEndpoint`, не из заголовка Host. Для локального tunnel с loopback endpoint скачать файл можно с компьютера сервера; удалённому клиенту нужен доступный HTTPS endpoint.
- `upload_asset` принимает ровно один источник: `file` (файл из ChatGPT, объект с временным HTTPS `download_url` и `file_id`), `svg` (исходный текст), `url` (HTTP/HTTPS), `contentBase64` (обычный Base64 с padding, без data URI; требует `contentType`). Необязательные `assetId`, `commandId`, `name` (для изображения, например `Illustration/Coast house`). Явно переданный некорректный путь отклоняется с `INVALID_RESOURCE_PATH` без изменения ревизии; сгенерированное имя используется только при отсутствии подходящей подсказки. Для файлов, доступных в ChatGPT, метаданные инструмента `openai/fileParams` указывают на `file`: не нужно превращать изображение в текст. Необязательные `mime_type` и `file_name` используются как подсказки; файл скачивается тем же защищённым импортом URL, проверяется реальный формат. Передавайте `targetDocumentId` при нескольких разрешённых документах. Не публикуйте временные подписанные ссылки.
  Примеры: `{"svg":"<svg xmlns=\"http://www.w3.org/2000/svg\"/>"}`, `{"url":"https://example.com/logo.svg"}`, `{"contentType":"image/svg+xml","contentBase64":"PHN2ZyB4bWxucz0naHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmcnLz4="}`. Для повторной доставки сохраняйте тот же commandId и payload. Результат содержит assetId, метаданные и ревизию. После загрузки изображения создайте Image с `properties: {"asset": {"assetId": "UUID"}}`.

REST и MCP используют одну команду, проверку формата, SHA-256, хранилище, журнал и правила доступа. Все поддерживаемые форматы доступны через MCP без конвертации. Актуальный перечень MIME-типов определяется серверным реестром и публикуется в `list_assets.supportedContentTypes` и `tools/list` (`upload_asset.contentType`). Анимированные изображения воспроизводятся браузером через обычный Image; оригинальные байты сохраняются. Растровые изображения ограничены 4096 пикселями по каждой оси, 4 Ми пикселей на кадр, 256 кадрами и 64 Ми пикселей суммарно. Лимиты ресурса и Base64 берите из `list_assets` и схемы `upload_asset`; максимальная длина Base64 вычисляется как 4 × ceil(maxAssetBytes / 3). Лимит авторизованного MCP POST включает JSON. URL импортируется сервером с проверкой SSRF, лимитом 5 МиБ и таймаутом 15 секунд; сохраняются исходные байты, а не внешняя ссылка. Пути файловой системы не поддерживаются. Операция загрузки самостоятельная, не входит в execute_batch. Отзыв доступа блокирует новые операции.

Схема `tools/list` оставляет все свойства в едином объекте: взаимоисключающие источники проверяются сервером, точные альтернативы `oneOf` доступны через `get_tool_schema(name="upload_asset", full=true)`. Если внешний MCP-клиент показывает меньше MIME-типов, чем `list_assets`, сравните его схему с актуальным ответом `tools/list` самого сервера. После обновления сервера обновите или повторно импортируйте инструменты в клиенте и проверьте новую сессию. Старый снимок схемы внешнего клиента не обновляется изменением серверного реестра сам по себе.

Чтение: `get_document`, `list_pages`, `list_screens`, `get_screen`, `get_node`, `list_children`, `get_screen_tree`, `list_node_types`, `get_node_schema`, `list_token_types`, `get_token_schema`, `list_tokens`, `get_token_usages`, `list_scenarios`, `get_screen_layout`.

Прокручиваемый Frame: `get_node_schema` для `Frame` возвращает варианты свойства `overflow` (`Visible`, `Clip`, `ScrollVertical`, `ScrollHorizontal`, `ScrollBoth`) и `scrollbarVisibility` (`Auto`, `Always`, `Hidden`). Например, `set_node_properties` с `{"nodeId":"UUID","properties":{"overflow":"ScrollVertical","scrollbarVisibility":"Hidden"}}` включает вертикальную прокрутку без видимых полос. В HTTP API используются те же свойства в типизированной форме `{"type":"enum","value":"ScrollVertical"}`. См. [семантику layout](../.idd/intent/IDD-0005.spec-layout.md).

Редактирование: `create_page`, `rename_page`, `create_screen`, `rename_screen`, `resize_screen`, `duplicate_screen`, `delete_screen`, `create_node`, `rename_node`, `set_node_properties`, `remove_node_properties`, `move_node`, `delete_node`, `create_token`, `set_token_value`, `rename_token`, `delete_token`, `create_scenario`, `update_scenario`, `delete_scenario`, `save_version`.

Все инструменты доступны через tools/list со схемами и описаниями. В режиме одного документа цель определяется разрешением. В режиме рабочей области передавайте targetDocumentId в каждый вызов, относящийся к документу. Для постраничного чтения используйте offset, limit (1–100), revision; дерево по умолчанию ограничено глубиной 3. Ответ содержит структурированные данные; ошибки содержат status REJECTED и code. Изменения возвращают commandId, revision и идентификаторы результата. Для повторной доставки используйте тот же commandId. Перед операциями с expectedRevision прочитайте актуальную ревизию. При конфликте обновите состояние, а не перезаписывайте данные вслепую.

`delete_screen` принимает screenId, expectedRevision и необязательный commandId. Удаляет экран и его содержимое; при сохранённых внешних ссылках возвращает SCREEN_IN_USE без изменения ревизии.

Команды create_page, create_screen, create_node и duplicate_screen принимают необязательный параметр name. Имя — метаданные объекта, а не визуальное свойство. Если имя не передано или равно null, сохраняется прежнее поведение; имя проверяется по тем же правилам, что и при переименовании. Создание и именование выполняются одной атомарной операцией.

Свойства определяются профилем (get_node_schema). При detail=full в описании каждого свойства поле inputSchema содержит JSON Schema именно для входного значения create_node / set_node_properties, включая канонические значения, возвращаемые get_node. Для составных значений схемы генерируются из тех же типизированных DTO, которые десериализует сервер. anyOf описывает альтернативные формы, например литерал цвета и ссылку на токен. Проверки существования и совместимости ссылок по-прежнему выполняются в контексте документа. В восьмизначных HEX-цветах альфа-канал находится в конце. Передавайте числа, строки, логические значения, цвета #RRGGBB или #RRGGBBAA, ссылки {"tokenId":"UUID"} и тени {"offsetX":0,"offsetY":12,"blurRadius":32,"spreadRadius":0,"color":"#0F172A29"}. Канонические формы чисел, строк, логических значений и enum: {"type":"number|string|boolean|enum","value":...} (используйте фактический type). Цвет: {"type":"color","red":37,"green":99,"blue":235,"alpha":255}; внутри тени цвет может быть HEX или RGBA с type=color или без него, у самой тени type=shadow необязателен. Ссылки принимаются с type=token, asset или style и соответствующим tokenId, assetId или styleId, либо без type. Свойства можно смешивать в одном запросе; весь объект properties из get_node можно передать без преобразований совместимому узлу. Ссылки не заменяются вычисленными значениями.

Начните с `list_token_types` и `get_token_schema` (параметр type). Ответ содержит valueSchema, example, category, сведения о темах и ссылках; для Dimension и Number выбирайте обязательную категорию и соответствующую схему valueSchemaByCategory. Схемы являются операциями чтения; проверка наличия ссылок и циклов выполняется по документу. Для create_token и set_token_value доступны компактные значения и выражения из list_tokens: {"expression":"alias","tokenId":"UUID"} и {"expression":"literal","value":{"type":"color","red":37,"green":99,"blue":235,"alpha":255}}. Типизированные значения литералов: color, spacing, geometry (поле radius), dimension, number, fontFamily, fontWeight, shadow, typography и typographyFields (атомарные выражения в полях типографики). Компактный create_token с типом Spacing без category сохраняет прежнее поведение (Dimension/Spacing); канонические выражения с типом Spacing сохраняют legacy-тип. Inline typography узла не является редактируемым типом текущего профиля; свойство typography принимает ссылку на токен. Создание и изменение стилей выполняются через upsert_style; чтение через list_styles. Загрузка изображений и шрифтов выполняется через upload_asset. create_node и set_node_properties применяют свойства атомарно. move_node использует нулевой индекс и ожидаемого родителя. create_scenario и update_scenario принимают event и список actions, MVP поддерживает navigate со screenId. save_version создаёт именованную неизменяемую версию.

## Property validation errors

Для create_node, set_node_properties, create_token и set_token_value ошибки сохраняют существующие status, code, message, commandId и revision (если доступны). Дополнительные поля: property — путь во входном запросе, expected — ожидаемый тип, формат или ограничение, actual — фактический тип или краткое описание нарушения. Необязательные поля отсутствуют, если информация недоступна. StructuredContent и TextContent содержат одинаковую диагностику; IsError остаётся true. Возвращается первая ошибка, без частичного применения команды. Содержимое строковых значений не включается в диагностику.

| Некорректный ввод | property | expected | actual |
| --- | --- | --- | --- |
| fontSize: "large" | fontSize | Number (или ссылка на токен) | String |
| Тень без blurRadius | shadow.blurRadius | Number | Missing |
| backgroundColor: "blue" | backgroundColor | #RRGGBB or #RRGGBBAA | Invalid color format |
| inputType: "Email" | inputType | Text, Password | Unsupported enum value |

Для ссылок и сложных свойств путь содержит вложенное поле (например, backgroundColor.tokenId), для create_token — light или dark, для set_token_value — value. Допустимые формы и ограничения узлов доступны через get_node_schema; существование и совместимость ссылок проверяются доменной валидацией. Для синтаксически корректной ссылки ошибки различают отсутствующий и несовместимый ресурс; ограничения значений токенов проверяются доменом (например, диапазон opacity 0–1). Диагностика сохранённых отказов команд воспроизводится при повторе commandId.

## Примеры аргументов tools/call

| Инструмент | Аргументы (UUID — заполнитель) |
| --- | --- |
| get_document | {} |
| list_screens | {"pageId":"UUID","offset":0,"limit":20} |
| get_screen_tree | {"screenId":"UUID","depth":3} |
| create_screen | {"pageId":"UUID","width":800,"height":600,"name":"Login"} |
| create_node | {"parentId":"UUID","kind":"Frame","name":"Authentication card","properties":{"width":360,"height":400,"backgroundColor":"#FFFFFF"}} |
| create_token | {"name":"spacing.dialog","type":"Spacing","light":32,"dark":32} |
| set_node_properties | {"nodeId":"UUID","properties":{"paddingRight":{"tokenId":"UUID"},"shadow":{"offsetX":0,"offsetY":12,"blurRadius":32,"spreadRadius":0,"color":"#0F172A29"}}} |
| create_scenario | {"screenId":"UUID","nodeId":"UUID","event":"Click","actions":[{"type":"navigate","screenId":"UUID"}]} |

Для отзыва откройте MCP-доступ на главной странице и нажмите «Отозвать» рядом с подключением либо выключите MCP. Произвольные команды и импорт целых документов не предоставляются.

## Проверка

```sh
dotnet restore --locked-mode
dotnet test tests/FigVam.Server.Tests --filter FullyQualifiedName~Mcp
cd tests/FigVam.Ui.Tests
npm ci
npx playwright install chromium
npx playwright test mcp-login-flow.spec.js
```

Перед Playwright соберите решение в Debug. Автоматизированная проверка использует тестовые токены на loopback и официальный .NET MCP-клиент; браузерный тест проверяет протокол и визуальные пиксели из исходного Login Flow, не создавая элементы через REST или UI.

### Воспроизводимый AI smoke test

Подключите MCP-клиент к пустому документу. Включите только FigVam MCP и передайте агенту следующий запрос (без предписанного порядка вызовов):

> Создай прототип Login Flow: экран Login размером 800×600 с фоном #EEF2F7, белой карточкой 360×400, скруглением 16, тонкой рамкой и мягкой тенью. В карточке размести Sign in, пояснение, поля Username и Password, синюю кнопку Login. Используй токен spacing.dialog=32 для правого отступа. Поле Password должно быть нативно маскированным. Дублируй экран как Login Error и добавь красный текст Invalid password. Настрой Click кнопки и Submit поля пароля на переход к Login Error. Сохрани версию Login and invalid password. Используй только MCP FigVam, самостоятельно исследуй профиль свойств и проверяй результаты.

Проверьте появление элементов в открытом редакторе, тени, отступы, порядок, переходы по кнопке и Enter, сохранение версии и отзыв доступа. После перезапуска откройте документ снова, убедитесь, что прототип сохранён, а действующий токен по-прежнему работает; после отзыва он недействителен. Для тестирования небольших моделей повторите тот же запрос с выбранной локальной моделью.


## Автономный рендеринг экрана

`render_screen` — read-only MCP-инструмент. Обязателен `screenId` (GUID), необязательны `theme` (Light или Dark) и `revision` (текущая ревизия). Если тема не указана, используется Light: выбранная в открытой вкладке тема не передаётся серверу. Например:

```json
{"screenId":"UUID","theme":"Dark"}
```

Предоставьте прямой MCP-доступ или доступ ChatGPT Tunnel в меню основного редактора. После этого вкладку можно закрыть. Вызов не меняет состояние редактора, историю или документ. Отзыв разрешения отменяет рендеринг или отклоняет его результат.

Сервер использует Microsoft.Playwright и общий DOM-рендерер Preview. Chromium получает изолированный снимок выбранной ревизии, без сетевого доступа к документам. PNG получается через Screenshot API в масштабе 1:1 (размеры округляются вверх). Метаданные: screenId, theme, revision, width, height. PNG не сохраняется. Ограничения: 45 с с учётом ожидания очереди, 5 MiB PNG, 4096 px по каждой оси, 4 Mi пикселей.

Коды ошибок: SCREEN_NOT_FOUND, INVALID_THEME, ACCESS_DENIED (отзыв в процессе операции; отозванный токен при новом запросе отклоняется транспортом), RENDER_UNAVAILABLE, RENDER_FAILED, RENDER_TIMEOUT, RENDER_REVISION_MISMATCH, IMAGE_TOO_LARGE. При отсутствии актуальных ресурсов старое изображение не возвращается.

Адресный SSE передаёт только запросы рендеринга. Ответ с PNG привязан к запросу, документу, пользователю, сессии, ревизии, теме и размерам. Не используются захват вкладки, экрана или рабочего стола и дополнительные сервисы.


### Инспекция и симуляция (P2)

- `get_screen_tree`: `includeProperties: true` добавляет исходные свойства всех элементов страницы результата; по умолчанию ответ остаётся прежним. Сохраняются глубина, offset/limit и ревизия.
- `get_node` и `get_screen_tree`: `includeResolvedProperties: true, theme: "Dark"` добавляют отдельные resolvedProperties с эффективными значениями и defaults. Light используется по умолчанию. Параметры дерева независимы. Исходные ссылки на токены и стили не заменяются. Ошибки разрешения возвращаются в resolutionDiagnostics.
- `get_node_schema`: по умолчанию `detail: "summary"`. Используйте пакетный `kinds` вместо повторных одиночных вызовов.

### Экономное обнаружение свойств контролов

- `{"kinds":["Frame","Text","Button","TextInput","Image","Checkbox"]}` — summary: общие `propertyGroups` и метаданные `nodes`. Каждая секция `propertyGroups` содержит `kinds` — виды узлов (если отсутствует, секция применима ко всем запрошенным видам) и массив `properties` с дескрипторами. В каждом дескрипторе `names` — свойства с одинаковым контрактом. Принадлежность к видам записывается один раз на секцию. Один и тот же (kind, property) присутствует ровно один раз. У одиночного запроса метаданные вида находятся в корне. Отсутствие required означает false. Summary не сообщает defaults.
- `{"kind":"Button","detail":"compact"}` — дополнительно `defaultGroups`: секции с теми же правилами `kinds` и словарём `values` (имя свойства → число, строка, boolean, HEX или ссылка вместо типизированной обёртки). Отсутствие свойства в defaultGroups конкретного вида означает, что профиль не задаёт значение. Различия defaults не дублируют контракты свойств. Общие форматы сложных значений находятся в formats. 
- `{"kind":"Button","detail":"full","properties":["linearGradient"]}` — полные метаданные и точная JSON Schema только выбранного свойства. Пакетный full возвращает массив nodes, каждый со своим properties.
- `{"kind":"NumericInput","fields":["controlTemplate","functionalActions"]}` — только метаданные вида и выбранные секции. fields допускает properties, controlTemplate, functionalActions; properties фильтрует имена в выбранных видах, неизвестные для всех выбранных видов имена отклоняются. Нельзя передавать kind и kinds одновременно.
- По умолчанию JSON возвращается только в structuredContent; `responseFormat:"text"` преобразует тот же результат в JSON-текст.
- Нетривиальные форматы свойств получают hint из метаданных доменного профиля (например, options: id=Label на каждой строке). Схемы формируются из того же источника, что и валидация; формат сохранения документов не меняется.
- `get_token_schema`: новый тип Shadow без категории, значения Light/Dark включают offsetX, offsetY, blurRadius, spreadRadius, color. Создавайте через create_token, привязывайте свойство shadow объектом {"tokenId":"UUID"}, изменяйте через set_token_value.
- `simulate_preview`: передайте screenId, theme и events, например {"screenId":"UUID","theme":"Dark","events":[{"nodeId":"UUID","event":"Change","value":"demo"},{"nodeId":"UUID","event":"Submit"}],"includeImage":true}. Возвращаются initialScreenId, activeScreenId, theme, steps с scenarioIds/executedActions, demoValues и diagnostics. Пароли не возвращаются в текстовой трассе. Каждый вызов независим; операции чтения и симуляции не изменяют документ или редактор.
- Для обоих инструментов используется Chromium, установленный Playwright (версия совпадает с версией .NET-пакета). После сборки: `pwsh src/FigVam.Server/bin/Debug/net10.0/playwright.ps1 install chromium`. На Linux для установки системных зависимостей используйте `install --with-deps chromium`. Для опубликованного приложения запустите `playwright.ps1` из каталога публикации от имени пользователя приложения либо установите браузер в общий `PLAYWRIGHT_BROWSERS_PATH`. Chromium должен поддерживать sandbox. При отсутствии браузера запрос изображения возвращает RENDER_UNAVAILABLE; остальные функции работают.

### Управление токенами и тематический layout

- `rename_token`: tokenId, name, необязательные expectedRevision и commandId. Ссылки сохраняются по ID.
- `delete_token`: tokenId, обязательный expectedRevision, необязательный commandId. Используемый токен отклоняется с TOKEN_IN_USE; ответ содержит до 20 зависимостей из ревизии отказа и referenceCount.
- `get_token_usages`: tokenId, необязательные revision, offset (0), limit (50, максимум 100). Возвращает прямые и косвенные зависимости обеих тем.
- `get_screen_layout`: необязательный theme (Light по умолчанию, Dark); ответ содержит theme. Недопустимое значение — INVALID_THEME.
- Успешный `render_screen` и `compare_screen` возвращают `renderDiagnostics` (до 32 уникальных пар ID узла/свойство) для проблем, обнаруженных браузерным renderer; PNG может оставаться пригодным для просмотра, но сравнение не должно считаться доказательством полного соответствия. В `simulate_preview` эти предупреждения входят в `inspectionDiagnostics`. Текст и значения свойств из страницы не возвращаются.
- `simulate_preview`: simulationStatus отражает результат событий независимо от render.status (NotRequested, Completed, Failed, Skipped). Ошибка рендеринга после выполненных событий не изменяет simulationStatus и не откатывает состояние сессии. `Mcp__RenderConcurrency` задаёт число одновременных заданий (по умолчанию 2, от 1 до 16). При запуске через Aspire можно задать `Mcp:RenderConcurrency` в конфигурации AppHost.

`get_token_schema(type, compact: true)` использует общие форматы compactAlias, canonicalAlias и canonicalLiteral. literalSchema (либо literalSchemaByCategory) задаёт ограничения непосредственного значения; canonicalTag и payloadField определяют каноническую оболочку скалярного значения. Для Color/Shadow имеется canonicalValueSchema, а для Typography — ограничения плоского литерала и типы, категории, ограничения и обязательность вложенных полей typographyFields. Полная JSON-схема по-прежнему доступна без compact.

Button, TextInput и интерактивные контролы используют общий набор визуальных состояний Default/Hover/Pressed/Focused/Disabled/Selected/Invalid там, где состояние применимо. Для state-оформления доступны activeColor, hoverBackgroundColor, pressedBackgroundColor, focusBorderColor/focusBorderWidth и invalidBorderColor с поддержкой токенов. Для нативного оформления disabledOpacity (0–1, по умолчанию 0.55, Number.Opacity token) сохраняет или приглушает заданные цвета, не меняя доступность. focusBorderStyle принимает ссылку {styleId} на обычный BorderStyle. Только явно заданные (в том числе унаследованные) поля стиля переопределяют границы в состоянии Focused. Цвета, толщины, стороны, тип линии и скругления используют ту же модель, что borderStyle. Если ссылка не задана, сохраняются прежние focusBorderColor и focusBorderWidth. Для нативных Button, TextInput, Checkbox, RadioButton и Switch необязательные hoverTextColor, pressedTextColor и focusTextColor принимают обычный цвет или {tokenId}. Например, set_node_properties с properties: {"hoverTextColor":"#FFFFFF","pressedTextColor":"#EEEEEE"}. Без свойства сохраняется обычный цвет текста. При сочетании состояний заданный цвет Pressed приоритетнее Hover, затем Focused; Disabled/Selected и явно оформленные варианты шаблона сохраняют свой приоритет. Пользовательские шаблоны, включая числовой контрол, управляют оформлением собственными вариантами. Для TextInput дополнительно доступны paddingTop/paddingRight/paddingBottom/paddingLeft (Dimension/Spacing) и placeholderColor. lineHeight доступен Text, TextInput и Button. Текущее состояние Preview не записывается в документ.


### Варианты экрана

- `create_screen_variant(screenId, variantId, name)` — создать вариант с наследованием базового экрана.
- `set_screen_variant_properties(screenId, variantId, nodeId, properties, expectedRevision)` — атомарно задать переопределения.
- `remove_screen_variant_override(screenId, variantId, nodeId, property, expectedRevision)` — восстановить наследование.

Все три команды доступны в `execute_batch`, где ревизия задаётся только на уровне всего пакета.

### Адаптивные диапазоны ширины

`create_screen_variant` принимает необязательный объект `widthRange`: например, `{"minWidth":null,"maxWidth":600}` создаёт Mobile-диапазон. Нижняя граница включена, верхняя исключена; null — открытая граница. Обычный вариант не содержит widthRange. Диапазоны не перекрываются, а в промежутках сохраняется Base/обычный вариант. Используйте тот же ID и те же команды переопределений; list_screen_variants возвращает widthRange.

Например, для уже созданного Frame с двухколоночным Grid:
1. `create_screen_variant(screenId, mobileId, "Mobile", widthRange: {maxWidth:600})`.
2. `set_screen_variant_properties(screenId, mobileId, frameId, {gridColumns:"Fill:1"}, expectedRevision)`.
3. `get_screen_layout(screenId, viewportWidth:390)` возвращает вычисленную геометрию и activeBreakpointId; `viewportWidth:800` использует другие активные правила. Независимый ручной вариант можно передать в variantId.
4. `render_screen(screenId, viewportWidth:390)` возвращает PNG при той же ширине. Для конкретного состояния, темы и ручного варианта используйте обычную Preview-сессию и её ID/версию.
5. `edit_screen_breakpoint(screenId, mobileId, "Phone", {maxWidth:560}, expectedRevision)` изменяет диапазон, сохраняя overrides. Явный widthRange:null удаляет диапазон и его overrides, не экран.

Диапазоны применяются к оформлению, геометрии, видимости и существующим типизированным ссылкам/привязкам свойств. Состояние введённых значений и контракт их проверки остаются общими. В редакторе выбирайте диапазон и тестовую ширину отдельно от ручного варианта; сброс свойства восстанавливает наследование. Preview выбирает диапазон автоматически, не записывая изменения документа.


## execute_batch

Пакет выполняется в одной транзакции SQLite с одной итоговой ревизией. Поддерживаются create_page, rename_page, create_screen, rename_screen, resize_screen, duplicate_screen, create_node, rename_node, move_node, delete_node, set_node_properties, remove_node_properties, create_token, set_token_value, rename_token, delete_token, create_scenario, update_scenario, delete_scenario. Аргументы берутся из схем одноимённых инструментов; вложенные commandId и expectedRevision запрещены. Остальные предусловия сохраняются. Ссылки — строго объекты с единственным ключом "$ref": "operationId.resultField", где resultField — pageId, screenId, nodeId, tokenId или scenarioId. Ссылки допустимы внутри объектов и массивов. Максимум 128 операций и 1 MiB. Ошибка содержит failedOperation, operationIndex, code, message, rolledBack; временные ID не возвращаются. Повтор commandId возвращает сохранённый исходный результат. История хранит один патч, Undo/Redo применяются к целому пакету. Пример (замените expectedRevision актуальной ревизией get_document):

```json
{"expectedRevision":1,"operations":[
  {"id":"page","command":"create_page","arguments":{"name":"Login"}},
  {"id":"screen","command":"create_screen","arguments":{"pageId":{"$ref":"page.pageId"},"width":800,"height":600}},
  {"id":"ink","command":"create_token","arguments":{"name":"login.ink","type":"Color","light":"#00000040","dark":"#FFFFFF60"}},
  {"id":"shadow","command":"create_token","arguments":{"name":"login.shadow","type":"Shadow","light":{"offsetX":0,"offsetY":4,"blurRadius":8,"spreadRadius":0,"color":{"tokenId":{"$ref":"ink.tokenId"}}},"dark":{"offsetX":0,"offsetY":4,"blurRadius":8,"spreadRadius":0,"color":{"tokenId":{"$ref":"ink.tokenId"}}}}},
  {"id":"button","command":"create_node","arguments":{"parentId":{"$ref":"screen.screenId"},"kind":"Button","properties":{"text":"Login","shadow":{"tokenId":{"$ref":"shadow.tokenId"}}}}}
]}
```

Shadow принимает прежний прямой RGBA или вложенный компактный color: {tokenId: UUID}. Каноническое представление вложенной ссылки — literal со значением type: shadowFields и color: {expression: alias, tokenId: UUID}. Разрешение возвращает обычный shadow с RGBA, но хранение, DTCG и зависимости сохраняют ссылку. Полный пример Login Prototype с обеими темами, Typography, вложенным Color, вводом и переходами находится в tests/FigVam.Ui.Tests/mcp-login-flow.spec.js.

### Полный Login Prototype

Готовый JSON: [examples/login-prototype-batch.json](examples/login-prototype-batch.json). Перед вызовом `execute_batch` замените `expectedRevision` на ревизию из `get_document`. Пример используется непосредственно в Playwright-сценарии автономного MCP-рендеринга. Повторный вызов с тем же `commandId` возвращает исходные идентификаторы.

### Control Gallery

Готовый JSON: [examples/control-gallery-batch.json](examples/control-gallery-batch.json). Batch создаёт документ-галерею всех интерактивных контролов, Light/Dark токены, примеры визуальных состояний, determinate/indeterminate ProgressBar и сценарии SetDemoValue/ResetPreview. Для нового документа используйте `expectedRevision: 0`; для уже созданного — текущую ревизию из `get_document`.

### Пользовательские шрифты

`upload_asset` принимает `font/woff2`, `font/woff`, `font/ttf`, `font/otf` с дополнительным объектом `font`: `familyId`, `familyName`, `faceId`, `faceName`, `weightFrom`, `weightTo`, `style` (0 — normal, 1 — italic). Одинаковый familyId используется для непересекающихся начертаний одного семейства. Например, переменный шрифт имеет weightFrom=100, weightTo=900. Используйте familyName в существующем свойстве fontFamily или в типографическом токене. Каталог и байты принадлежат ревизии документа, а не системе. Обе версии Preview регистрируют шрифты через FontFace; ошибки загрузки не маскируются системным fallback. Пока загрузка с метаданными доступна через MCP, отдельный UI импорта шрифтов не входит в задачу.


## Графические элементы

Типы Ellipse, Line и Icon доступны через существующие команды создания и изменения узлов. Используйте профиль документа для получения актуальных типов, допустимых значений и метаданных свойств. Примеры словарей свойств (типизированная форма HTTP API):

```json
{"iconName":{"type":"string","value":"circle"},"strokeWidth":{"type":"number","value":2}}
```

```json
{"lineDirection":{"type":"enum","value":"Horizontal"},"endArrow":{"type":"enum","value":"Filled"},"borderPattern":{"type":"enum","value":"Dashed"},"rotation":{"type":"number","value":30}}
```

```json
{"linearGradient":{"type":"linearGradient","angle":90,"stops":[{"position":0,"color":{"red":255,"green":0,"blue":0,"alpha":255}},{"position":1,"color":{"red":0,"green":0,"blue":255,"alpha":128}}]}}
```

Вместо поля color у точки можно передать tokenId существующего цветового токена. Позиции нормализованы от 0 до 1; угол соответствует CSS linear-gradient. Наконечники: None, Open, Filled. Типы границы: Solid, Dashed, Dotted. SVG загружается через upload_asset с contentType image/svg+xml и используется как обычный ресурс Image. Поддерживаются декларативная анимация, стили, фильтры и маски. SVG отображается только через HTML img; сервер проверяет XML и ограничения размера/сложности. `render_screen` и `simulate_preview` возвращают статический PNG-снимок без управления временем анимации.


### Редактируемые векторные контуры

`Path` содержит один открытый или замкнутый контур. MCP принимает и возвращает `properties.pathData` как короткую строку: абсолютные M (начальная точка), L (прямая), C (кубическая кривая, сначала две управляющие точки, затем конечная) и Z (замыкание). Координаты опорных точек нормированы на ширину и высоту узла, 0..1; управляющие точки могут выходить за них в пределах [-8,9]. Это не произвольный SVG и не разбор HTML. Каждый сегмент начинается с команды. Предпочтительный вызов для моделей — `create_path`, без вложенного properties (placement/style опциональны):

```json
{"parentId":"SCREEN_UUID","x":20,"y":20,"width":180,"height":100,"pathData":"M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1","borderWidth":3,"borderColor":"#2F57BF"}
```

В `set_path(nodeId,pathData,expectedRevision?)` передайте новую **полную** строку `pathData`, сохраняя все координаты и команды, которые не требуется менять. `get_node` с `propertyNames:["pathData"]` читает ту же строку, без списка внутренних управляющих точек. Для замкнутого контура используйте Z; если замыкающий сегмент кривой, завершите C в начальной точке, затем Z. Пример: `M 0 0 L 1 0 L 1 1 C 0.7 1 0 0.3 0 0 Z`. Обычные create_node/set_node_properties тоже принимают строку pathData. В редакторе и HTTP API геометрия хранится типизированным набором опорных точек с отдельными ручками, а не строкой SVG.

`convert_shape_to_path(nodeId, expectedRevision, commandId?)` атомарно преобразует эллипс, линию без наконечников или пустой совместимый Frame в Path; доступно и в `execute_batch`. Неподдерживаемые преобразования отклоняются без потери данных. [Эксперимент выбора компактного интерфейса](evaluations/path-tool-interface/README.md).

## Структурные группы

- `group_nodes`: nodeIds (два или более ID с общим родителем), expectedRevision, необязательные groupId и commandId.
- `ungroup_nodes`: groupId, expectedRevision, необязательный commandId.
- `duplicate_group`: groupId, expectedRevision, необязательные newGroupId и commandId.
- `convert_frame_to_group`: frameId, expectedRevision, необязательный commandId; для непустого Frame, когда преобразование сохраняет оформление, данные и видимую геометрию.

Операции используют общую транзакцию с REST `edit-nodes`, меняют структуру во всех вариантах экрана и занимают один шаг истории. Group также доступен как обычный kind для create_node; его свойства: x, y, rotation, transformScale, visible, editorLocked. Размер вычисляется сервером. transformScale=1 соответствует исходному размеру; x/y — логическое начало координат, layout box содержит originX/originY относительно своих границ. Не задавайте Group width/height, фон или layout.

## Shared screen guides

- `list_guides(screenId, revision?)` returns the screen item with its `guides` list.
- `create_guide(screenId, axis, position, expectedRevision, guideId?, commandId?)` returns the new `guideId`.
- `move_guide(screenId, guideId, position, expectedRevision, commandId?)` changes only the coordinate.
- `delete_guide(screenId, guideId, expectedRevision, commandId?)` removes a guide.

Axis `x` means vertical and `y` means horizontal. Position is a finite non-negative logical UI coordinate relative to the screen origin. Guides are shared across variants, not visual nodes. Commands require edit permission, participate in Undo/Redo and collaboration, and use the same revision checks as HTTP. Read the latest revision before editing. HTTP: `GET /api/v1/documents/{documentId}/screens/{screenId}?fields=guides` and `POST /api/v1/documents/{documentId}/commands/edit-screen-guides` with `commandId`, `screenId`, `expectedRevision`, `action` (`create`, `move`, `delete` or legacy `import`) and `guides` (array of `{id, axis, position}`; one item except import). Move/delete identify the existing guide by ID and do not change its axis.

## Split Layout

Используйте обычный Frame с `layout: "Split"`. Профиль вида Frame возвращает свойства `splitOrientation` (Horizontal/Vertical), `splitRatio` (0..1, 0.5), `splitterThickness` (6) и `splitterColor`. Создайте до двух непосредственных Frame-панелей через `create_node`, затем добавляйте содержимое в панели. Третья панель и непосредственные узлы иных видов не допускаются. Для сложной компоновки используйте вложенные Split. Цвет и толщина допускают совместимые токены. `get_screen_layout` возвращает вычисленные bounds, `splitterBounds` в координатах контейнера, `splitActualRatio`, `splitAvailableLength`, `splitMinimumRatio`, `splitMaximumRatio`. Используйте обычное обновление свойств для изменения сохранённой пропорции и обычный захват экрана для проверки внешнего вида. Пример для `execute_batch`: [SplitView IDE](examples/split-view-batch.json) (новый пустой документ, revision 0).

## Семантическое тестирование шаблонов

`get_node_schema(kind: "Button" | "NumericInput" | "TabControl")` возвращает `controlTemplate` и `functionalActions`. Вызов `simulate_preview` с пустым массивом `events` сообщает `functionalParts` (до 128, общее количество в `functionalPartsTotal`): адрес владельца, роль, доступность, поддерживаемые действия, фактическое числовое значение/ограничения либо выбранную вкладку. Для больших экранов используйте страницы `get_screen_layout` с `preview: true` и метаданными `renderNodes`.

Вызовы `simulate_preview`:

```json
{"screenId":"SCREEN_UUID","events":[
  {"nodeId":"NUMERIC_UUID","role":"ValueEditor","event":"Change","value":"5"},
  {"nodeId":"NUMERIC_UUID","role":"Increment","event":"Click"},
  {"nodeId":"NUMERIC_UUID","role":"Increment","event":"Hover"},
  {"nodeId":"NUMERIC_UUID","role":"ValueEditor","event":"Focused"}
],"includeImage":true}
```

```json
{"screenId":"SCREEN_UUID","events":[
  {"nodeId":"TAB_CONTROL_UUID","role":"Header","tabId":"TAB_CONTENT_UUID","event":"Click"},
  {"nodeId":"TAB_CONTROL_UUID","role":"Header","tabId":"TAB_CONTENT_UUID","event":"Pressed"},
  {"nodeId":"TAB_CONTROL_UUID","role":"Header","tabId":"TAB_CONTENT_UUID","event":"Default"}
]}
```

`Click` для Increment/Decrement запускает Change владельца, для Header — Change при фактическом изменении выбора. `ValueEditor` принимает Change с числовой строкой и Submit (необязательная числовая строка). Старые события без role сохраняются. Hover, Pressed, Focused заменяют полный набор временных флагов одной части; Default сбрасывает его. Для Button можно опустить role: канонический адрес — ClickSurface. Pressed не вызывает Click, а Focused не перемещает DOM-фокус. Discovery сообщает primaryVisualRole, roleOptional, transientStates и headerRequiresTabId. Для сочетаний используйте SetState с value, например "Hover, Focused". Selected, Disabled и Invalid не задаются такими событиями. `partStates` в ответе содержит временные переопределения.

Коды в diagnostics/steps: PREVIEW_CONTROL_DISABLED, PREVIEW_PART_DISABLED, NUMERIC_RANGE_LIMIT, CONTROL_ROLE_NOT_FOUND, TAB_NOT_FOUND, TAB_ID_REQUIRED, PREVIEW_NODE_UNAVAILABLE, UNSUPPORTED_PREVIEW_ACTION, INVALID_NUMERIC_VALUE, INVALID_PART_STATE. Недопустимое событие прекращает воспроизведение, предыдущие выполненные события остаются только в локальном результате. На границе диапазона значение не изменяется.

`render_screen` и `get_screen_layout` принимают одинаковые дополнительные поля `numericValues`, `tabSelections`, `controlPartStates`, `tabHeaderStates`, `partStates`. Например:

```json
{"screenId":"SCREEN_UUID","theme":"Light","partStates":[
  {"nodeId":"NUMERIC_UUID","role":"Increment","state":"Hover"},
  {"nodeId":"NUMERIC_UUID","role":"ValueEditor","state":"Focused"},
  {"nodeId":"TAB_CONTROL_UUID","role":"Header","tabId":"TAB_CONTENT_UUID","state":"Pressed"}
]}
```

Список `partStates` имеет приоритет над прежними картами временных ключей. Он принимает Default, Hover, Pressed, Focused или их сочетание через запятую; последнее переопределение канонического адреса побеждает. Default подавляет legacy-карты. Некорректные адреса и недоступные части отклоняются с кодом, nodeId, role/tabId (если применимо) и причиной; PNG при ошибке не возвращается. Идентификатор вкладки — ID её контейнера; для переиспользуемого контрола адресуется конкретный экземпляр. Без runtime-параметров `get_screen_layout` сохраняет прежний design-layout; для полного соответствия Preview передайте `preview: true`. `render_screen` всегда использует Preview layout. Все вызовы изолированы от сохранённой ревизии.

### Проверка существующей демонстрации

Read-only smoke-тест [test-control-templates-showcase.mjs](examples/test-control-templates-showcase.mjs) использует MCP-доступ к документу Features Demo. Запустите обновлённый сервер, выдайте доступ к этому документу и передайте endpoint/token через переменные окружения FIGVAM_MCP_URL и FIGVAM_MCP_TOKEN. Node.js 22+: `node docs/examples/test-control-templates-showcase.mjs`. Скрипт автоматически находит страницы Control Templates (кроме библиотеки), проверяет шаг, disabled, выбор вкладки, временные состояния, совпадение PNG и неизменность ревизии. Он не создаёт и не изменяет элементы документа.

### Визуальные состояния обычной кнопки

`simulate_preview` (все примеры используют конкретные occurrence ID):

```json
{"screenId":"SCREEN_UUID","events":[{"nodeId":"BUTTON_UUID","event":"Hover"}],"includeImage":true}
```

Эквивалентная явная адресация:

```json
{"screenId":"SCREEN_UUID","events":[{"nodeId":"BUTTON_UUID","role":"ClickSurface","event":"Hover"}]}
```

Комбинация и сброс через другой вид адреса:

```json
{"screenId":"SCREEN_UUID","events":[{"nodeId":"BUTTON_UUID","event":"SetState","value":"Hover, Focused"},{"nodeId":"BUTTON_UUID","role":"ClickSurface","event":"Default"}]}
```

Тот же контекст для `render_screen` или `get_screen_layout`:

```json
{"screenId":"SCREEN_UUID","partStates":[{"nodeId":"BUTTON_UUID","state":"Hover, Focused"},{"nodeId":"NUMERIC_UUID","role":"Increment","state":"Pressed"},{"nodeId":"TABS_UUID","role":"Header","tabId":"TAB_UUID","state":"Focused"}]}
```

Без `role` составной NumericInput или TabControl отклоняется с CONTROL_ROLE_REQUIRED и перечнем ролей. Disabled отклоняет ненулевые транзитные флаги, но допускает Default. Все вызовы остаются read-only.


### Диагностика запущенной сборки

После выдачи доступа к документу вызовите `get_server_info` без аргументов. Он возвращает версию и Git SHA, встроенные в реально загруженную серверную сборку, а не HEAD рабочей копии. `buildId` — MVID сборки, `processStartedAtUtc` — время запуска процесса, `mcpContractVersion` — версия контракта MCP (увеличивается при несовместимых изменениях). `gitCommit` может быть null при сборке без Git-метаданных; `buildTimestamp` — null, если сборка не была явно помечена временем. Для воспроизводимости не добавляем текущее время автоматически. При необходимости передайте UTC timestamp как MSBuild-свойство `FigVamBuildTimestamp` при build/publish. В публикации CI передаёт точный checkout SHA и UTC timestamp в Docker build args `FIGVAM_GIT_COMMIT` и `FIGVAM_BUILD_TIMESTAMP`; smoke-проверка контейнера сравнивает их с ответом `get_server_info`.

При расхождении возможностей: сравните `gitCommit` с `git rev-parse HEAD`, остановите старый AppHost и tunnel-client, пересоберите и запустите сервер, затем сравните свежий `tools/list` непосредственно на /mcp и через туннель. Если сервер публикует новые инструменты, а подключённый клиент видит старые, обновите discovery/схемы соединения. Не меняйте права доступа или токены ради диагностики.

## Preview Progressive Discovery (W6)

There is one runtime API. No legacy response-contract version is needed. Use `simulate_preview` with `responseMode`:

| Mode | Output |
|---|---|
| Summary (default) | Execution result and pinned session metadata; no expanded state |
| Changes | Net changes from the previous committed snapshot, plus previousSessionVersion |
| Inspection | Requested discovery sections and effective properties |
| Full | Detailed diagnostic projection |

Start a session with `{"screenId":"<uuid>","events":[]}`. Continue with its sessionId, sessionVersion, a fresh operationId and events. Retry with the original operationId/version. Supply responseMode explicitly when the next step requires detail. For example, the following snippets are argument objects (replace IDs):

```json
{"screenId":"<uuid>","sessionId":"<uuid>","sessionVersion":1,"events":[],"responseMode":"Inspection","effectiveNodeIds":["<occurrence-uuid>"],"includeFunctionalParts":true}
```

Read a screen overview using Inspection without effectiveNodeIds, then use discover_preview_collections with sessionId/sessionVersion: omit repeaterId for overview, specify repeaterId for a page of record keys, and itemKey for a record, effective controls and relevant variables. Use occurrenceId for events or collectionAddress for a semantic record address. The record's nodeId is its authored source, not a derived identity. A nested collection owner occurrenceId is the repeaterId of the nested collection. For diagnostics includeAllVariables=true; for normal discovery only declared dependencies are returned. The view and current counts are revision/version-pinned. No raw dataset fixtures are required.

For a popup or overlay, use Inspection with includeSurfaces=true or Changes to discover the runtime surface ID, then call get_screen_layout:

```json
{"previewSessionId":"<uuid>","previewSessionVersion":2,"previewSurfaceId":"<surface-uuid>","nodeId":"<occurrence-uuid>","includeRenderNodes":false}
```

The screen is inferred from the runtime surface. Supplying a conflicting screenId is rejected. The zero UUID (or omitted previewSurfaceId) identifies the base screen.

Use functionalPartOffset/functionalPartLimit and collectionOffset/collectionLimit for simulate_preview (maximum 128 each). discover_preview_collections defaults to 32 and caps each independently at 64; other standard pages cap at 100. Offsets are zero-based, results are deterministic for the pinned revision/session version, and a next page exists when offset + limit < total. The schema publishes the bounds. get_document accepts offset, limit and revision for pages; list_assets pages asset and font metadata independently using the same offset/limit. get_component(includeDetails=false) avoids full definition metadata; get_node_schema filters by kind, detail and fields.

For a failed inspection/render after events, read the execution result separately from inspectionDiagnostics and render.status. Do not retry committed events merely to obtain details; use Inspection on the returned version. Protected control values are omitted. Changes are net state differences, not an execution log; CollectionContentChanged/RuntimeDatasetChanged/EffectivePropertiesInvalidated direct the agent to re-inspect affected context. Full is reserved for debugging.

## Рабочая область, пакеты и история

Все подключения аккаунта используют один список. `list_documents` перечисляет до восьми выбранных редактируемых документов; `create_document` создаёт пустой документ и добавляет его в список, `open_document` проверяет явно заданную цель, `duplicate_document` копирует указанную ревизию с ресурсами и добавляет копию в список. Создание и копирование при заполненном списке отклоняются с MCP_DOCUMENT_LIMIT. Передавайте `targetDocumentId` в запросах к документу; при единственном разрешённом документе большинство вызовов допускают его отсутствие. Открытие не переключает неявную глобальную цель. Права проверяются заново. `undo_document`, `redo_document`, `save_version`, `list_document_versions` относятся к авторской истории.

Component Packages: `analyze_component_package_export`, `export_component_package`, `analyze_component_package_import`, `import_component_package`, `get_component_package_import_result`. Используется существующий формат `.figvamlib`. Экспорт возвращает данные порциями, импорт проверяет Base64, содержимое и ожидаемую ревизию. Для inline-транспорта предел Base64 — 6 МиБ. Большие пакеты передавайте последовательно через put_component_package_chunk (до 120 КиБ исходных байтов за вызов, общий SHA-256 и размер, offset в байтах), затем используйте uploadId вместо packageBase64 в анализе и импорте. Одновременно доступна одна загрузка на разрешение, привязанная к целевому документу. discard_component_package_upload освобождает её; отзыв доступа также освобождает временные байты. Анализ не меняет документ. После импорта запросите результат по commandId для постраничного чтения фактического сопоставления ID.

## Диагностика Runtime

- Для `get_screen_layout` в Playground используйте screenId из результата старта, sessionId и sessionVersion; сохранённый документ не содержит временный экран.
- `simulate_preview` с `responseMode: "Inspection"` и `includeFunctionalParts: true` раскрывает также повторяемые контролы; используйте функциональную пагинацию. `occurrenceId` — runtime-экземпляр, `nodeId` — адрес взаимодействия с владельцем части, `surfaceId` — поверхность, `role` — функциональная роль, `tabId` и `partKey` уточняют динамическую часть. `runtimeAddress` дополняет их исходным узлом, идентичностью экземпляра компонента и адресом записи, если применимо. Передавайте возвращённые адреса, не вычисляйте GUID сами.
- `get_property_binding` сообщает `bindingContext`: поддерживаемые источники, собственный или унаследованный контекст, владельца и операции настройки. Для параметра компонента используйте `set_property_binding` с property `parameter:<UUID>`, а не `repeater.bindings`.
- `manage_preview_session` принимает `operation`, не `action`; схема публикует необходимые параметры операций. Playground start/inspect включает `interactionPoints`, разрешённые в текущем временном контексте, без исполнения внешних реакций.
- `executedActions` и `behaviorTrace` различают известные типы действий; для операций коллекции трассировка включает доступные ключи, цели, количество изменённых записей и пути свойств, не значения защищённых полей.

### Binding Context: компактные примеры

Аргументы `set_property_binding` для назначения контекста контейнеру (UUID заменяются на реальные идентификаторы):

- Dataset: `{"nodeId":"<container>","property":"context","expression":{"type":"datasetValue","datasetId":"<dataset>","binding":{"path":[{"type":"property","name":"detail"}],"operation":"Value","expectedType":"Object"}}}`.
- SelectedItem: `{"nodeId":"<container>","property":"context","expression":{"type":"collectionState","repeaterId":"<repeater>","field":"SelectedItem","selectedItemBinding":{"path":[],"operation":"Value","expectedType":"Object"}}}`. Коллекция должна иметь стабильный ключ и Single Selection.
- Уточнение родительского контекста: `{"nodeId":"<child-container>","property":"context","expression":{"type":"itemValue","useBindingContext":true,"binding":{"path":[{"type":"property","name":"detail"}],"operation":"Value","expectedType":"Object"}}}`. Для чтения поля дочернего элемента используйте тот же itemValue, но с типом свойства, например String для text.

`sourceComponentInstanceId` — авторский anchor экземпляра, `componentInstanceId` — его фактический runtime anchor (для обычного экземпляра может совпадать, для повторяемого отличается), `componentDefinitionId` — ID определения. Если контрол не принадлежит экземпляру, все три поля отсутствуют или null. Для Playground нового определения временный anchor не является сохранённым экземпляром; для существующего экземпляра исходный ID сопоставляется с авторским. `collectionAddress` отсутствует вне keyed записи; surfaceId=пустой UUID обозначает базовый экран. `sourceNodeId` не является адресом действия внутри повторяемого шаблона: для действия используйте occurrenceId и роль.

### Guided demonstrations (Markdown)

Use `get_guided_scenario_schema` for the Markdown syntax; the guide catalog is separate from the prototype's event handlers (`create_scenario`, `list_scenarios`). Author the prototype's screen transitions and behavior first.

- `create_guided_scenario` accepts `markdown`, `startScreenId`, `expectedRevision`, optional `bindings`, `scenarioId` and `commandId`. Each binding maps an alias without `@` to `{screenId, nodeId?}`; omit `nodeId` for a screen. Unbound node aliases resolve to a unique authored tag on the current screen. Pinned targets retain their identity and never silently rebind. The browser uses the same server compiler.
- Use `set_node_tag(nodeId, tag)` to set a searchable tag or pass explicit null to clear it. Tags may repeat; automatic Markdown alias lookup succeeds only for one matching authored node on the current screen. `get_screen_tree(tag=...)` finds all matches, not just one; `get_node(fields="name,tag")` returns the canonical value compactly. The legacy `set_node_semantic_key` tool, batch command, `semanticKey` read field and filter remain accepted for older clients and reference the same saved value; inconsistent tag/semanticKey filters are rejected. The V1 document, version snapshots and journal retain the existing storage name for compatibility. Intents remain separate: `list_design_intents` / `set_design_intent` describe explicit user requirements and designer rationale, not locator tags.
- `list_guided_scenarios` (paginated) and `get_guided_scenario` read metadata and full saved definitions at an optional revision.
- `update_guided_scenario` replaces a saved scenario (omitted bindings retain existing stable targets); `delete_guided_scenario` removes it. Both require its `scenarioId` and `expectedRevision`. Retry writes with the same `commandId`.
- Guided `click @alias` accepts Buttons and Checkboxes and uses the ordinary Preview interaction, including updating a Checkbox value. Disabled or hidden targets block the run.
- `run_guided_scenario` starts a fresh, isolated revision-pinned Preview session; it does not wait for banner or highlight durations. The result is `Completed` or `Blocked` with step receipts; a blocked scenario stops at its first unsuccessful action or expectation. Use the returned `initialScreenId`, `sessionId` and `sessionVersion` with `simulate_preview` to inspect state, or `activeScreenId` with `render_screen` to render the session snapshot. Close when finished using `manage_preview_session` with operation `Close`. The saved document, active editor and original datasets remain unchanged.

### Сравнение Preview с внешним снимком

`compare_screen` — read-only операция. Передайте `screenId` и при необходимости
`revision`/`theme`, или `previewSessionId` и `previewSessionVersion` из
`simulate_preview`. Внешний снимок передаётся одним источником:
`externalAssetId` (ресурс документа в ревизии сравнения), `file` (вложенный
PNG/JPEG/WebP) или `contentBase64` с необязательным `contentType`. Временные
изображения не сохраняются; `expectedExternalSha256` позволяет проверить хеш.

```json
{"screenId":"UUID","externalAssetId":"UUID","referenceSide":"External","includeImage":true}
```

`referenceSide: "External"` (по умолчанию) сообщает коррекции для Preview,
`"Preview"` — для внешней реализации. `dx` и `dy` — коррекция из исправляемого
изображения к эталону (отрицательные значения влево и вверх). Размеры должны
совпадать; скрытое масштабирование не выполняется. `exactChangedPixels` и
`changedPixels` — точное и пороговое сравнение. `motions` содержат координаты,
смещения и кандидатов узлов Preview, полученных из той же проекции рендера.
Кандидаты не доказывают причину различия. `antialiasingPixels` — вероятные отличия сглаживания краёв (детектор Pixelmatch), выделенные после поиска смещений. `residuals` — остальные неразрешённые области. `changedPixels = motionExplainedPixels + antialiasingPixels + residualPixels`; точное и пороговое сравнение не меняются.
`includeImage:true` добавляет PNG-карту: синие области и стрелки —
сопоставленные смещения, жёлтые — вероятное сглаживание, оранжевые — остаток; стрелки увеличены для
читаемости. Численные смещения имеют приоритет. Если ограничение сложности
не позволяет искать смещения, `motionAnalysisLimited` сообщает об этом;
пиксельная разница остаётся доступной.

### Слои заливки и эффектов (Frame, Ellipse)

Свойства `fills` и `effects` — упорядоченные массивы (до 16 записей). Передаются через существующие `create_node` / `set_node_properties`. Порядок заливок: первая сверху. Пустой массив явно отключает заливку или эффекты; отсутствие свойства сохраняет старые скалярные настройки. При наличии `fills` скрыты `backgroundColor` и `linearGradient`; при наличии `effects` — `shadow`, `innerShadow`, `layerBlur`, `backgroundBlur`. Старые значения сохраняются как резервные (в том числе в старых документах). Прямая запись в скрытое свойство через `set_node_properties` или `set_screen_variant_properties` отклоняется с `INVALID_PROPERTY_VALUE` и указанием активной коллекции. Измените коллекцию или удалите её через `remove_node_properties`, чтобы снова использовать прежние свойства. `opacity` и `blendMode` остаются независимыми. Полный массив заменяется атомарно. Указывать `id` нового слоя не нужно; сгенерированный `id` сохраняется при повторной отправке канонического значения из `get_node`.

```json
{"properties":{"fills":[{"kind":"linear","angle":90,"stops":[{"position":0,"color":"#FFFFFF00"},{"position":1,"color":"#2563EB80"}]},{"tokenId":"FILL_TOKEN_UUID"}],"effects":[{"kind":"shadow","offsetX":0,"offsetY":4,"blurRadius":8,"spreadRadius":0,"color":"#00000040"},{"kind":"blur","radius":4}]}}
```

В `fills`: `solid` — `color` или `colorTokenId`; `linear` — угол и точки; `radial` — точки и центр (`centerX`, `centerY`, от 0 до 1); `image` — `assetId`, `fit` (`Cover`, `Contain`, `Stretch`), `focalX`, `focalY` (от 0 до 1). Для ссылки на Fill-токен указывайте только `tokenId`. Для отключения слоя без удаления добавьте `enabled:false`. В `effects`: `shadow` с `inner:true` для внутренней тени, `blur` с `background:true` для размытия фона. Вместо параметров тени или радиуса можно передать соответствующий Shadow/Dimension Radius токен. Эффекты компонуются по стадиям браузера, а не произвольным межслойным порядком.

Создание Fill-токена: `create_token(name, type:"Fill", light:{kind:"solid",color:"#2563EB"}, dark:{kind:"solid",color:"#60A5FA"})`; обе темы могут ссылаться на существующий Color-токен посредством `colorTokenId`. `get_token_schema` и `get_node_schema` содержат точные допустимые поля и компактный формат. Общий `get_node_schema` показывает короткие примеры; для полной схемы запросите `properties:["fills","effects"]` с `detail:"full"` (или `detail:"compact"` для компактного literal-контракта).

CSS-экспорт сохраняет идентификаторы токенов. Для image-заливок переменная `--figvam-asset-<UUID без дефисов>` должна быть задана потребителем как `url(...)` на изображение из пакета FigVam; это не внешний URL и не встроенные байты. Позиция и размер изображения остаются в нейтральной структуре ресурса. DTCG не поддерживает Fill-токен (экспорт возвращает диагностическое сообщение вместо молчаливой потери заливки); для переноса используйте пакет FigVam. SVG Path и нативные контролы пока используют прежние свойства, без имитации многослойной заливки.

### Design Inspector

`inspect_design(screenId, viewportWidth?, theme?, revision?, variantId?, nodeId?, mode?, severity?, category?, offset?, limit?)` — read-only. Returns severity, issue codes, authored node IDs, numeric evidence and coverage. Default mode `layout` does not start Chromium. `rendered` additionally checks external-font loading and supported plain-text native scroll metrics, without returning PNG. Native line clamp/transforms, complex compositing and generated/unmaterialized occurrences may be explicitly unmeasured. Use `get_node` or existing editing commands to correct a finding. Recheck at the new confirmed revision; use the same pinned revision for subsequent pages. Actual font resource availability may differ between rendered requests.

Example: `{"screenId":"UUID","viewportWidth":390,"theme":"Light","limit":20}`. Filters: `severity` = Error, Warning, Suggestion; `category` = Structure, Layout, Typography, DesignSystem, Accessibility. `summary` counts all checked findings and filtered count; `coverage` reports skipped/partial checks. Partial is not a clean bill of health. The inspector does not change the document or Preview session.

Shared libraries: `list_shared_libraries`, `list_installed_libraries`,
`publish_library_version`, `analyze_library_version`,
`install_library_version`, `detach_shared_library`. A release is immutable.
Installation stores its complete dependency closure within the target document.
Select the source and target documents for MCP access; document authorization
still applies. Analyze first and use its revision as expectedRevision, together
with a new commandId, for explicit install/update. Disconnecting the source
does not invalidate the consumer. Detach retains local IDs and converts the
entire snapshot into editable local resources.
