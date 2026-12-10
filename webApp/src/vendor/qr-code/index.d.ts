/** The matrix interface of Kazuhiko Arase's QRCode for JavaScript. */
export default class QRCode {
  constructor(typeNumber: number, errorCorrectionLevel: number);
  addData(payload: string): void;
  make(): void;
  getModuleCount(): number;
  isDark(row: number, column: number): boolean;
}
