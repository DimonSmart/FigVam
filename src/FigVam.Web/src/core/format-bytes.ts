import { t as translate } from "../i18n/language";
export function formatBytes(n: number): string {
  if (n < 1024) return n + translate(" Б");
  if (n < 1024 ** 2) return (n / 1024).toFixed(1) + translate(" КиБ");
  if (n < 1024 ** 3) return (n / 1024 ** 2).toFixed(1) + translate(" МиБ");
  return (n / 1024 ** 3).toFixed(1) + translate(" ГиБ");
}
