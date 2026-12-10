import { Component, computed, input } from '@angular/core';
import QRCode from '../../vendor/qr-code';
import QRErrorCorrectLevel from '../../vendor/qr-code/QRErrorCorrectLevel';

const quietZone = 4;

/** Renders a check-in token as an SVG QR code that staff scanners decode back to the token. */
@Component({
  selector: 'talent-check-in-qr',
  // Scanners need dark modules on white, so the code, its four-module quiet zone and the padding around it stay
  // white in the dark theme too. White is not a theme token: it must not switch with the theme.
  styles: `
    :host { display: block; padding: 0.5rem; border-radius: 0.75rem; background: #fff; }
    .check-in-qr { display: block; width: 100%; height: auto; }
  `,
  template: `
    <svg class="check-in-qr" role="img" aria-label="Check-in QR code" shape-rendering="crispEdges"
      [attr.viewBox]="'0 0 ' + qr().size + ' ' + qr().size">
      <rect width="100%" height="100%" fill="#fff" />
      <path [attr.d]="qr().path" fill="#000" />
    </svg>
  `,
})
export class CheckInQr {
  readonly token = input.required<string>();

  readonly qr = computed(() => {
    const code = new QRCode(-1, QRErrorCorrectLevel.M);
    code.addData(this.token());
    code.make();
    const count = code.getModuleCount();
    let path = '';
    for (let row = 0; row < count; row++) {
      for (let column = 0; column < count; column++) {
        if (code.isDark(row, column)) path += `M${column + quietZone} ${row + quietZone}h1v1h-1z`;
      }
    }
    return { size: count + quietZone * 2, path };
  });
}
