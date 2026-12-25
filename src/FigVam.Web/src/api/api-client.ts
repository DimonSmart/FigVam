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
  400: 'Сервер отклонил запрос. Проверьте введённые значения.',
  403: 'Нет доступа к документу. Запросите права у владельца.',
  404: 'Документ не найден или больше недоступен.',
  409: 'Документ с таким идентификатором уже существует. Обновите список перед повторной попыткой.',
  429: 'Слишком много запросов. Повторите позже.',
};
const codes: Readonly<Partial<Record<string, string>>> = {
  INVALID_USER_PROFILE: 'Укажите имя до 100 символов и описание до 300 символов.',
  STORAGE_QUOTA_EXCEEDED: "Квота хранилища не позволяет выполнить запись. Освободите место.",
  STORAGE_OWNER_REQUIRED: "Другой владелец должен принять хранилище, удалив или изменив роль прежнего владельца.",
  RESOURCE_FOLDER_CONFLICT: 'Конфликт имён: ресурс или папка уже занимает этот путь.',
  INVALID_RESOURCE_PATH: 'Некорректный путь папки или попытка перемещения в собственную вложенную папку.',
  INVALID_RESOURCE_KIND: 'Неизвестный тип ресурсов.',
  INVALID_RESOURCE_ACTION: 'Неизвестная операция с папкой.',
  RESOURCE_FOLDER_NOT_FOUND: 'Папка больше не существует.',
  RESOURCE_NOT_FOUND: 'Один или несколько ресурсов больше не существуют.',
  RESOURCE_FOLDER_NOT_EMPTY: 'Сначала подтвердите перенос содержимого в родительскую папку.',
  RESOURCE_FOLDER_NO_CHANGE: 'Папка уже находится по этому пути.',
  INVALID_FONT_MANIFEST: 'Не удалось добавить шрифт. Проверьте имя семейства, совпадение начертаний и диапазон веса.',
  ASSET_TOO_LARGE: 'Файл превышает допустимый размер.',
  INVALID_ASSET_NAME: 'Укажите корректное имя изображения или путь папки.',
  DUPLICATE_ASSET_NAME: 'Изображение с таким именем уже существует.',
  ASSET_IN_USE: 'Изображение используется в документе и не может быть удалено.',
  INVALID_ASSET_URL: 'Укажите абсолютный HTTP или HTTPS URL изображения.',
  ASSET_URL_FORBIDDEN: 'Этот сетевой адрес запрещён политикой безопасности.',
  ASSET_DOWNLOAD_FAILED: 'Не удалось скачать изображение.',
  ASSET_DOWNLOAD_TIMEOUT: 'Превышено время загрузки изображения.',
  ASSET_CONTENT_TYPE_MISMATCH: 'Формат изображения не соответствует указанному MIME-типу.',
  UNSUPPORTED_PROFILE_VERSION: 'Версия профиля документа несовместима с текущей версией FigVam.',
  PROFILE_UNAVAILABLE: 'Профиль документа не установлен.',
  INVALID_PROFILE: 'Профиль документа некорректен.',
  REVISION_CONFLICT: 'Документ изменился. Обновите страницы и повторите действие.',
  SCREEN_IN_USE: 'Экран используется другими объектами. Удалите ссылки на него и его содержимое перед удалением.',
  PAGE_IN_USE: 'Страница используется другими объектами. Удалите ссылки на неё и её содержимое перед удалением.',
  PAGE_NOT_FOUND: 'Страница больше не существует. Обновите страницы.',
  SCREEN_NOT_FOUND: 'Экран больше не существует.',
  PARENT_NOT_FOUND: 'Экран или слой больше не существует.',
  PREVIEW_SESSION_NOT_FOUND: 'Сессия Preview завершена или истекла. Перезапустите эксперимент.',
  PREVIEW_SESSION_MEMORY_LIMIT: 'Превышен лимит памяти или 64 KiB сериализованной конфигурации временной сессии Preview.',
  PREVIEW_SESSION_LIMIT: 'Достигнут лимит сессий или одновременных запусков Preview.',
  INVALID_PLAYGROUND_SOURCE: 'Исходный компонент, экземпляр или назначение шаблона недоступны.',
  INVALID_PLAYGROUND_FIXTURE: 'Недопустимый JSON временного Dataset или Dataset не выбран.',
  INVALID_PLAYGROUND_VARIABLE: 'Значение не соответствует типу или ограничениям переменной.',
  PLAYGROUND_VISUAL_ONLY: 'Незавершённый шаблон доступен только для визуальной проверки.',
  INVALID_PLAYGROUND_CONTEXT: 'Некорректные контекстные значения контрола.',
  INVALID_PLAYGROUND_SLOT: 'Недопустимое содержимое слота.',
  PLAYGROUND_CONTEXT_PARAMETER_READ_ONLY: 'Параметр управляется функциональным контекстом контрола.',
  PLAYGROUND_TEMPLATE_ROLE_REQUIRED: 'Выберите назначение шаблона.',
  INVALID_PLAYGROUND_TEMPLATE: 'Шаблон несовместим с выбранной функциональной ролью.',
  REVISION_UNAVAILABLE: 'Ревизия больше недоступна.',
  INVALID_PAGE: 'Не удалось сохранить страницу: проверьте имя и ограничения документа.',
  FRAME_CONVERSION_EMPTY: 'В пустом фрейме нет слоёв для группировки.',
  FRAME_CONVERSION_INCOMPATIBLE: 'Фрейм нельзя преобразовать без потери оформления, настроек компоновки или данных.',
  FRAME_CONVERSION_CHANGES_LAYOUT: 'Фрейм нельзя преобразовать: это изменит положение или размеры слоёв в компоновке.',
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
      ?? errors[status] ?? 'Сервер не смог выполнить запрос. Повторите позже.');
    if ((code === 'SCREEN_IN_USE' || code === 'PAGE_IN_USE') && body.detail) this.message += ' ' + body.detail;
    if (code === 'INVALID_GUIDED_MARKDOWN' && body.detail) this.message = body.detail;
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
      throw new Error('Сессия завершена. Войдите повторно.');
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
      throw new TypeError('Получен неподдерживаемый формат изображения.');
    const png = await response.blob();
    assertCurrent();
    return png;
  };
  request.readZip = async (...args: RequestArgs): Promise<Blob> => {
    const { response, assertCurrent } = await readResponse(...args);
    if (response.headers.get('Content-Type') !== 'application/zip') throw new TypeError('Получен неподдерживаемый формат пакета.');
    const zip = await response.blob(); assertCurrent(); return zip;
  };
  request.readFont = async (path: string, contentType: string, signal: AbortSignal): Promise<ArrayBuffer> => {
    const { response, assertCurrent } = await readResponse(path, {}, signal);
    if (response.headers.get('Content-Type') !== contentType) throw new TypeError('Неподдерживаемый формат шрифта.');
    const bytes = await response.arrayBuffer();
    assertCurrent();
    return bytes;
  };
  return request;
}

export { parseDocumentList } from './document-list.js';
