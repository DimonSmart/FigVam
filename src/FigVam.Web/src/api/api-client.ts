import { t as translate } from "../i18n/language";
import { createAuthContext, type AuthPolicy } from './auth-client.js';

export interface ApiClientOptions {
  auth?: AuthPolicy;
  getToken: () => string;
  getSessionEpoch?: () => number;
  getSessionSignal?: () => AbortSignal;
  onUnauthorized: () => void;
}

interface ErrorBody {
  code?: string;
  detail?: string;
  property?: string;
  diagnostics?: unknown;
}

const errors: Readonly<Partial<Record<number, string>>> = {
  400: translate("Сервер отклонил запрос. Проверьте введённые значения."),
  403: translate("Нет доступа к документу. Запросите права у владельца."),
  404: translate("Документ не найден или больше недоступен."),
  409: translate("Документ с таким идентификатором уже существует. Обновите список перед повторной попыткой."),
  429: translate("Слишком много запросов. Повторите позже."),
};
const codes: Readonly<Partial<Record<string, string>>> = {
  EMAIL_UNAVAILABLE: translate("Отправка писем на сервере не настроена."),
  EMAIL_IN_USE: translate("Этот email уже используется другим аккаунтом."),
  INVALID_EMAIL: translate("Укажите корректный email."),
  EMAIL_UNCHANGED: translate("Укажите новый email."),
  EMAIL_NOT_CONFIRMED: translate("Сначала подтвердите email."),
  PASSWORD_CHANGE_FAILED: translate("Проверьте текущий пароль и требования к новому: не менее 8 символов, буквы разного регистра и цифра."),
  LAST_LOGIN_METHOD: translate("Нельзя отключить последний доступный способ входа."),
  GOOGLE_ALREADY_LINKED: translate("Google уже подключён."),
  INVALID_USER_PROFILE: translate("Укажите имя до 100 символов и описание до 300 символов."),
  STORAGE_QUOTA_EXCEEDED: translate("Квота хранилища не позволяет выполнить запись. Освободите место."),
  STORAGE_OWNER_REQUIRED: translate("Другой владелец должен принять хранилище, удалив или изменив роль прежнего владельца."),
  RESOURCE_FOLDER_CONFLICT: translate("Конфликт имён: ресурс или папка уже занимает этот путь."),
  INVALID_RESOURCE_PATH: translate("Некорректный путь папки или попытка перемещения в собственную вложенную папку."),
  INVALID_RESOURCE_KIND: translate("Неизвестный тип ресурсов."),
  INVALID_RESOURCE_ACTION: translate("Неизвестная операция с папкой."),
  RESOURCE_FOLDER_NOT_FOUND: translate("Папка больше не существует."),
  RESOURCE_NOT_FOUND: translate("Один или несколько ресурсов больше не существуют."),
  RESOURCE_FOLDER_NOT_EMPTY: translate("Сначала подтвердите перенос содержимого в родительскую папку."),
  RESOURCE_FOLDER_NO_CHANGE: translate("Папка уже находится по этому пути."),
  INVALID_EXTERNAL_FONT_URL: translate("Укажите прямой WOFF2 URL Google Fonts (fonts.gstatic.com)."),
  INVALID_FONT_MANIFEST: translate("Не удалось добавить шрифт. Проверьте имя семейства, совпадение начертаний и диапазон веса."),
  ASSET_TOO_LARGE: translate("Файл превышает допустимый размер."),
  INVALID_ASSET_NAME: translate("Укажите корректное имя изображения или путь папки."),
  DUPLICATE_ASSET_NAME: translate("Изображение с таким именем уже существует."),
  ASSET_IN_USE: translate("Изображение используется в документе и не может быть удалено."),
  INVALID_COMPARISON_REQUEST: translate("Выберите один внешний снимок и состояние Preview."),
  INVALID_COMPARISON_IMAGE: translate("Для сравнения нужен статический снимок PNG, JPEG или WebP."),
  COMPARISON_SIZE_MISMATCH: translate("Размеры Preview и снимка должны совпадать."),
  COMPARISON_REFERENCE_CHANGED: translate("Снимок изменился. Выберите его заново."),
  COMPARISON_TIMEOUT: translate("Сравнение заняло слишком много времени. Уменьшите размер экрана."),
  INVALID_ASSET_URL: translate("Укажите абсолютный HTTP или HTTPS URL изображения."),
  ASSET_URL_FORBIDDEN: translate("Этот сетевой адрес запрещён политикой безопасности."),
  ASSET_DOWNLOAD_FAILED: translate("Не удалось скачать изображение."),
  ASSET_DOWNLOAD_TIMEOUT: translate("Превышено время загрузки изображения."),
  ASSET_CONTENT_TYPE_MISMATCH: translate("Формат изображения не соответствует указанному MIME-типу."),
  UNSUPPORTED_PROFILE_VERSION: translate("Версия профиля документа несовместима с текущей версией FigVam."),
  PROFILE_UNAVAILABLE: translate("Профиль документа не установлен."),
  INVALID_PROFILE: translate("Профиль документа некорректен."),
  REVISION_CONFLICT: translate("Документ изменился. Обновите страницы и повторите действие."),
  SCREEN_IN_USE: translate("Экран используется другими объектами. Удалите ссылки на него и его содержимое перед удалением."),
  PAGE_IN_USE: translate("Страница используется другими объектами. Удалите ссылки на неё и её содержимое перед удалением."),
  PAGE_NOT_FOUND: translate("Страница больше не существует. Обновите страницы."),
  SCREEN_NOT_FOUND: translate("Экран больше не существует."),
  PARENT_NOT_FOUND: translate("Экран или слой больше не существует."),
  PREVIEW_SESSION_NOT_FOUND: translate("Сессия Preview завершена или истекла. Перезапустите эксперимент."),
  PREVIEW_SESSION_MEMORY_LIMIT: translate("Превышен лимит памяти или 64 KiB сериализованной конфигурации временной сессии Preview."),
  PREVIEW_SESSION_LIMIT: translate("Достигнут лимит сессий или одновременных запусков Preview."),
  INVALID_PLAYGROUND_SOURCE: translate("Исходный компонент, экземпляр или назначение шаблона недоступны."),
  INVALID_PLAYGROUND_FIXTURE: translate("Недопустимый JSON временного Dataset или Dataset не выбран."),
  INVALID_PLAYGROUND_VARIABLE: translate("Значение не соответствует типу или ограничениям переменной."),
  PLAYGROUND_VISUAL_ONLY: translate("Незавершённый шаблон доступен только для визуальной проверки."),
  INVALID_PLAYGROUND_CONTEXT: translate("Некорректные контекстные значения контрола."),
  INVALID_PLAYGROUND_SLOT: translate("Недопустимое содержимое слота."),
  PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY: translate("Параметр управляется функциональным контекстом контрола."),
  PLAYGROUND_TEMPLATE_ROLE_REQUIRED: translate("Выберите назначение шаблона."),
  INVALID_PLAYGROUND_TEMPLATE: translate("Шаблон несовместим с выбранной функциональной ролью."),
  REVISION_UNAVAILABLE: translate("Ревизия больше недоступна."),
  INVALID_PAGE: translate("Не удалось сохранить страницу: проверьте имя и ограничения документа."),
  FRAME_CONVERSION_EMPTY: translate("В пустом фрейме нет слоёв для группировки."),
  FRAME_CONVERSION_INCOMPATIBLE: translate("Фрейм нельзя преобразовать без потери оформления, настроек компоновки или данных."),
  FRAME_CONVERSION_CHANGES_LAYOUT: translate("Фрейм нельзя преобразовать: это изменит положение или размеры слоёв в компоновке."),
};

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
function parseError(value: unknown): ErrorBody {
  if (!isRecord(value)) return {};
  return {
    code: typeof value.code === 'string' ? value.code : undefined,
    detail: typeof value.detail === 'string' ? value.detail : undefined,
    property: typeof value.property === 'string' ? value.property : undefined,
    diagnostics: value.diagnostics,
  };
}

export class ApiError extends Error {
  readonly code: string | undefined;
  readonly detail: string | undefined;
  readonly property: string | undefined;
  readonly diagnostics: unknown;

  constructor(readonly status: number, body: ErrorBody) {
    const code = body.code;
    super((code && Object.hasOwn(codes, code) ? codes[code] : undefined)
      ?? errors[status] ?? translate("Сервер не смог выполнить запрос. Повторите позже."));
    if ((code === 'SCREEN_IN_USE' || code === 'PAGE_IN_USE') && body.detail) this.message += ' ' + body.detail;
    if ((code === 'INVALID_GUIDED_MARKDOWN' || code?.startsWith('LIBRARY_') || code === 'INVALID_INSTALLED_LIBRARY' || code === 'INVALID_LIBRARY_VERSION') && body.detail) this.message = body.detail;
    this.name = 'ApiError';
    this.code = code;
    this.detail = body.detail;
    this.property = body.property;
    this.diagnostics = body.diagnostics;
  }
}

type RequestArgs = [
  path: string,
  options?: RequestInit,
  signal?: AbortSignal | null,
  isCurrent?: () => boolean,
];

export interface ApiClient {
  (...args: RequestArgs): Promise<unknown>;
  readPng(...args: RequestArgs): Promise<Blob>;
  readZip?(...args: RequestArgs): Promise<Blob>;
  readFont?(path: string, contentType: string, signal: AbortSignal): Promise<ArrayBuffer>;
  command?(...args: RequestArgs): Promise<unknown>;
}

export function createApiClient({ auth = createAuthContext(), getToken, getSessionEpoch, getSessionSignal, onUnauthorized }: ApiClientOptions): ApiClient {
  async function readResponse(
    path: string, options?: RequestInit, signal?: AbortSignal | null,
    isCurrent: () => boolean = () => true, retainCommandOutcome = false,
  ): Promise<{ response: Response; assertCurrent: () => void }> {
    const requestToken = getToken();
    const epoch = getSessionEpoch?.();
    const operationSignal = signal === undefined ? options?.signal : signal;
    const sessionSignal = getSessionSignal?.();
    const requestSignal = sessionSignal && operationSignal ? AbortSignal.any([sessionSignal, operationSignal]) : sessionSignal ?? operationSignal;
    const current = () => !requestSignal?.aborted && requestToken === getToken() && epoch === getSessionEpoch?.() && isCurrent();
    const assertCurrent = () => {
      if (!current())
        throw new DOMException('Cancelled', 'AbortError');
    };
    assertCurrent();
    const headers = new Headers(auth.authHeaders(requestToken, options?.method));
    if (options?.body) headers.set('Content-Type', 'application/json');
    new Headers(options?.headers).forEach((value, key) => headers.set(key, value));
    const response = await fetch(path, {
      ...options, signal: requestSignal, cache: 'no-store', credentials: auth.credentialsMode(), redirect: 'error', headers,
    });
    if (!retainCommandOutcome) assertCurrent();
    if (response.status === 401) {
      if (current()) onUnauthorized();
      if (retainCommandOutcome) throw new ApiError(401, {});
      throw new Error(translate("Сессия завершена. Войдите повторно."));
    }
    if (!response.ok) {
      const body: unknown = await response.json().catch(() => ({}));
      if (!retainCommandOutcome) assertCurrent();
      throw new ApiError(response.status, parseError(body));
    }
    return { response, assertCurrent };
  }
  const request = async (...args: RequestArgs): Promise<unknown> => {
    const { response, assertCurrent } = await readResponse(...args);
    const value: unknown = await response.json();
    assertCurrent();
    return value;
  };
  request.command = async (path: string, options?: RequestInit, signal?: AbortSignal | null, isCurrent?: () => boolean): Promise<unknown> => {
    const { response } = await readResponse(path, options, signal, isCurrent, true);
    return response.json();
  };
  request.readPng = async (...args: RequestArgs): Promise<Blob> => {
    const { response, assertCurrent } = await readResponse(...args);
    if (!['image/png', 'image/apng', 'image/jpeg', 'image/gif', 'image/webp', 'image/svg+xml'].includes(response.headers.get('Content-Type') ?? ''))
      throw new TypeError(translate("Получен неподдерживаемый формат изображения."));
    const png = await response.blob();
    assertCurrent();
    return png;
  };
  request.readZip = async (...args: RequestArgs): Promise<Blob> => {
    const { response, assertCurrent } = await readResponse(...args);
    if (response.headers.get('Content-Type') !== 'application/zip') throw new TypeError(translate("Получен неподдерживаемый формат пакета."));
    const zip = await response.blob(); assertCurrent(); return zip;
  };
  request.readFont = async (path: string, contentType: string, signal: AbortSignal): Promise<ArrayBuffer> => {
    const { response, assertCurrent } = await readResponse(path, {}, signal);
    if (response.headers.get('Content-Type') !== contentType) throw new TypeError(translate("Неподдерживаемый формат шрифта."));
    const bytes = await response.arrayBuffer();
    assertCurrent();
    return bytes;
  };
  return request;
}

export { parseDocumentList } from './document-list.js';
