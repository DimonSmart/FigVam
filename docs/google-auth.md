# Аутентификация FigVam (ASP.NET Core Identity)

FigVam использует ASP.NET Core Identity, Entity Framework Core и SQLite для единого хранилища пользователей. В браузере доступны Google OAuth и локальная форма username/password; обе используют cookie-сессию Identity. Способы входа включаются независимо настройками `Authentication:GoogleEnabled` и `Authentication:PasswordEnabled` (по умолчанию оба включены). Если оба выключены, сервер не запускается.

> Эта документация описывает **текущий этап миграции** в ветке `feature/aspnet-core-identity`. PR #153 и Issue #154 остаются незавершёнными до успешной проверки полного CI и требований безопасности. Не используйте реализацию в Production до закрытия Issue.

## Google OAuth

Зарегистрируйте в Google Cloud OAuth Client ID типа Web application и redirect URI `https://localhost:7146/signin-google` (или актуальный HTTPS URL сервера). Для локальной разработки храните секреты в user-secrets:

```powershell
dotnet user-secrets set "Authentication:Google:ClientId" "<client-id>" --project src/FigVam.Server
dotnet user-secrets set "Authentication:Google:ClientSecret" "<client-secret>" --project src/FigVam.Server
dotnet user-secrets set "Authentication:Google:BootstrapAdminEmail" "admin@example.com" --project src/FigVam.Server
```

Первый вход с подтверждённым Google email, соответствующим `BootstrapAdminEmail`, создаёт администратора, если хранилище пользователей пусто. Для уже созданных администратором аккаунтов привязка первого Google-входа разрешена **только** при отсутствии локального пароля и существующих внешних логинов. Привязка по совпадению email для пользователей с паролем намеренно запрещена. После привязки используется Google provider key, а не адрес email.

Для режима только локального входа установите `Authentication:GoogleEnabled=false`; при этом Google Client ID и Client Secret не требуются. Для режима только Google установите `Authentication:PasswordEnabled=false`. Свойство `Authentication:Mode=Google` определяет браузерный режим Identity; `Local` и `Test` пока сохранены как изолированные старые bearer-режимы для тестирования и требуют собственных ограничений окружения. Их совместимость с Identity остаётся пунктом проверки Issue #154.

## Локальный вход

Пользователь входит с именем пользователя и паролем. Администратор может создать пользователя по email и, опционально, назначить ему первоначальный пароль. Установлены ограничения сложности пароля и блокировка после неуспешных входов. Для запросов с изменением данных и анонимного password login требуется CSRF-токен из `GET /api/auth/session`, передаваемый заголовком `X-CSRF-TOKEN`.

Development-only тестовый аккаунт создаётся настройками `Authentication:DevelopmentUser:Enabled=true`, `UserName`, `Email` и `Password`. Не включайте такой seed в Production. По умолчанию имя пользователя — `test user`, пароль обязательно задаётся явно. Если ещё нет активного администратора, тестовый пользователь становится администратором.

## Сессии и управление доступом

Identity-cookie `__Host-FigVam` использует `HttpOnly`, `Secure`, `SameSite=Lax`, срок действия восемь часов. Блокировка пользователя обновляет Security Stamp и отзывает связанные MCP-разрешения. Безопасность входа и инвалидация сессий требуют полноценного тестирования перед выпуском.

В контроллере пользователей доступно создание аккаунтов и изменение флагов `Enabled` и `IsAdmin`; последний активный администратор защищён от отключения/понижения. Администратор приложения не становится автоматически владельцем документов.

Конфигурация `Authentication:RequireConfirmedEmail` поддерживается Identity, однако безопасная отправка токенов подтверждения email, подтверждение изменения email и UI этих операций **пока не реализованы**. Не включайте обязательное подтверждение email до завершения соответствующих механизмов. Самостоятельное восстановление пароля и автоматическая привязка Google к локальному аккаунту не входят в объём Issue #154.

## Хранение данных

База Identity: `<Storage:Directory>/figvam-identity.sqlite`; ключи Data Protection: `<Storage:Directory>/auth-keys`. Защищайте каталог и ключи средствами ОС и сохраняйте их при резервном копировании. При TLS termination на reverse proxy разрешайте forwarded headers только доверенным прокси.

## Проверка

```powershell
dotnet restore FigVam.sln --locked-mode
dotnet build FigVam.sln --no-restore
dotnet test tests/FigVam.Server.Tests/FigVam.Server.Tests.csproj --no-build
cd src/FigVam.Web
npm ci
npm run generate:api -- --no-build --check
npm run build
```

Полный CI, интеграционные тесты CSRF/блокировки/Google/bootstrap и OpenAPI должны пройти на **финальном HEAD** PR #153. Известные NuGet advisory GHSA-47j5-f64q-w7xc и GHSA-fq9x-gv3c-8fxr требуют обновления уязвимых зависимостей и lock-файлов без подавления предупреждений. Статус и недостающие действия ведутся в [Issue #154](https://github.com/DimonSmart/FigVam/issues/154).
