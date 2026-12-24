export function formatBytes(n: number): string {
  if (n < 1024) return n + ' Б';
  if (n < 1024 ** 2) return (n / 1024).toFixed(1) + ' КиБ';
  if (n < 1024 ** 3) return (n / 1024 ** 2).toFixed(1) + ' МиБ';
  return (n / 1024 ** 3).toFixed(1) + ' ГиБ';
}
