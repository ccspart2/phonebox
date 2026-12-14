const { test, expect } = require('@playwright/test');

test.beforeEach(async ({ page }) => {
  await page.clock.install({ time: new Date('2026-11-14T12:00:00') });
});

test('exchange shows a change only when both rates are available', async ({ page }) => {
  await page.addInitScript(() => {
    const config = JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'exchange-test', title: 'Exchange', widgets: [
        { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6, options: { symbols: ['USD', 'JPY', 'GBP'] } },
      ] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({
    json: { rates: { '2026-11-12': { EUR: 0.8333333333 }, '2026-11-13': { EUR: 0.7936507937, JPY: 126.98412698 } } },
  }));
  await page.goto('/panel/');
  const rows = page.locator('[data-id="exchange-test"] .fx-i');
  await expect(rows).toHaveCount(3);
  await expect(rows.filter({ hasText: 'USD' }).locator('.chg')).toContainText('5.00%');
  await expect(rows.filter({ hasText: 'JPY' }).locator('.fx-v')).toHaveText('160.00');
  await expect(rows.filter({ hasText: 'JPY' }).locator('.chg')).toHaveText('—');
  await expect(rows.filter({ hasText: 'GBP' }).locator('.chg')).toHaveText('—');
});


test('all unavailable rate sources restore the Rates unavailable empty state', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'rates-unavailable', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'EUR', symbols: ['USD'] } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({ status: 503, body: 'offline' }));
  await page.goto('/panel/');
  await expect(page.locator('[data-id="rates-unavailable"] .empty')).toContainText('Rates unavailable');
  await expect(page.locator('[data-id="rates-unavailable"] .fx-i')).toHaveCount(0);
});

test('BCRA history is used for ARS only when its setting is enabled', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'bcra-test', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  let requests = 0;
  await page.route('https://api.bcra.gob.ar/**', route => {
    requests++;
    return route.fulfill({
    json: { status: 200, results: [
      { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
      { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
    ] },
  });
  });
  await page.goto('/panel/');
  const row = page.locator('[data-id="bcra-test"] .fx-i');
  await expect(row).toHaveCount(1);
  await expect(row.locator('.fx-v')).toHaveText('1,470');
  await expect(row.locator('.chg')).toContainText('5.00%');
  await expect(page.locator('[data-id="bcra-test"] .w-sub')).toContainText('BCRA · 2026-11-13');
  await page.reload();
  await expect(page.locator('[data-id="bcra-test"] .fx-v')).toHaveText('1,470');
  expect(requests).toBe(1);
});

test('BCRA request dates use Argentina local day when the device is ahead', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-12-11T01:00:00Z'));
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'bcra-argentina-date', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  let requestedUrl = '';
  await page.route('https://api.bcra.gob.ar/**', route => {
    requestedUrl = route.request().url();
    return route.fulfill({ json: { status: 200, results: [
      { fecha: '2026-12-09', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
      { fecha: '2026-12-10', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
    ] } });
  });
  await page.goto('/panel/');
  await expect(page.locator('[data-id="bcra-argentina-date"] .fx-v')).toHaveText('1,470');
  const url = new URL(requestedUrl);
  expect(url.searchParams.get('fechaDesde')).toBe('2026-11-09');
  expect(url.searchParams.get('fechaHasta')).toBe('2026-12-10');
});

test('BCRA rejects a response row without the requested USD quote', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'bcra-missing-usd', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://api.bcra.gob.ar/**', route => route.fulfill({
    json: { status: 200, results: [
      { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'EUR', tipoCotizacion: 9999 }] },
    ] },
  }));
  await page.goto('/panel/');
  await expect(page.locator('[data-id="bcra-missing-usd"] .fx-v')).toHaveText('—');
});

test('central-bank providers make no request while their switches are off', async ({ page }) => {
  let providerRequests = 0;
  await page.addInitScript(() => {
    const config = JSON.stringify({
      night: { enabled: false }, rules: [], shortcuts: [],
      pages: [{ id: 'providers-off', title: 'Exchange', widgets: [
        { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
          options: { base: 'USD', symbols: ['ARS', 'RUB', 'COP'] } },
      ] }],
    });
    localStorage.setItem('cfg', config);
    localStorage.setItem('pb-demo-config', config);
  });
  await page.route(/(cbr\.ru|bcra\.gob\.ar|banrep\.gov\.co)/, async route => {
    providerRequests++;
    await route.abort();
  });
  await page.goto('/panel/');
  await expect(page.locator('[data-id="providers-off"] .fx-i')).toHaveCount(3);
  expect(providerRequests).toBe(0);
});


test('CBR history is normalized by nominal and inverted for RUB as base', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'cbr-test', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'RUB', symbols: ['USD'], cbr: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://www.cbr.ru/scripts/XML_valFull.asp', route => route.fulfill({
    contentType: 'application/xml',
    body: '<?xml version="1.0"?><Valuta><Item ID="R01235"><ISO_Char_Code>USD</ISO_Char_Code></Item></Valuta>',
  }));
  await page.route('https://www.cbr.ru/scripts/XML_dynamic.asp**', route => route.fulfill({
    contentType: 'application/xml',
    body: '<?xml version="1.0"?><ValCurs><Record Date="12.11.2026"><Nominal>2</Nominal><Value>160,00</Value></Record><Record Date="13.11.2026"><Nominal>2</Nominal><Value>168,00</Value></Record></ValCurs>',
  }));
  await page.goto('/panel/');
  const row = page.locator('[data-id="cbr-test"] .fx-i');
  await expect(row).toHaveCount(1);
  await expect(page.locator('[data-id="cbr-test"] .w-sub')).toContainText('CBR · 2026-11-13');
  await expect(row.locator('.chg')).toContainText('▼'); // the inverted rate moves down as RUB weakens
});

test('Banco de la República TRM history parses the official SDMX CSV schema', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'trm-test', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['COP'], banrep: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://totoro.banrep.gov.co/sdmx/rest/data/**', route => route.fulfill({
    contentType: 'application/vnd.sdmx.data+csv',
    body: 'DATAFLOW,FREQ,CURRENCY,CURRENCY_DENOM,EXR_TYPE,EXR_SUFFIX,TIME_PERIOD,OBS_VALUE,TIME_FORMAT,OBS_STATUS,OBS_CONF,OBS_PRE_BREAK,OBS_COM,BREAKS,COLLECTION,COMPILING_ORG,DISS_ORG,DOM_SER_IDS,PUBL_ECB,PUBL_MU,PUBL_PUBLIC,UNIT_INDEX_BASE,COMPILATION,COVERAGE,DECIMALS,NAT_TITLE,SOURCE_AGENCY,SOURCE_PUB,TITLE,TITLE_COMPL,UNIT,UNIT_MULT\nBANREP.CIE:DF_TRM(1.0),D,COP,USD,NR00,A,2026-11-12,4000,GD,A,F,,,,A,CO5,CO2,,,,,,,,2,Tasa Representativa del Mercado (TRM),CO5,,Exchange rate COP/USD,Exchange rate COP/USD,COP,0\nBANREP.CIE:DF_TRM(1.0),D,COP,USD,NR00,A,2026-11-13,4100,GD,A,F,,,,A,CO5,CO2,,,,,,,,2,Tasa Representativa del Mercado (TRM),CO5,,Exchange rate COP/USD,Exchange rate COP/USD,COP,0\n',
  }));
  await page.goto('/panel/');
  const row = page.locator('[data-id="trm-test"] .fx-i');
  await expect(row).toHaveCount(1);
  await expect(row.locator('.fx-v')).toHaveText('4,100');
  await expect(row.locator('.chg')).toContainText('2.50%');
  await expect(page.locator('[data-id="trm-test"] .w-sub')).toContainText('TRM · 2026-11-13');
});

test('a failed BanRep request is retried after reloading instead of being cached for the day', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'trm-retry', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['COP'], banrep: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  // The panel may mount the widget more than once while its initial config settles.
  // Fail every request during the first page load; only the explicit reload may succeed.
  let requests = 0;
  let allowSuccess = false;
  await page.route('https://totoro.banrep.gov.co/sdmx/rest/data/**', async route => {
    requests++;
    if (!allowSuccess) return route.fulfill({ status: 503, body: 'temporary failure' });
    return route.fulfill({ contentType: 'application/vnd.sdmx.data+csv', body:
      'TIME_PERIOD,OBS_VALUE\n2026-11-12,4000\n2026-11-13,4100\n' });
  });
  await page.goto('/panel/');
  await expect(page.locator('[data-id="trm-retry"] .fx-v')).toHaveText('—');
  const failedRequests = requests;
  expect(failedRequests).toBeGreaterThan(0);
  allowSuccess = true;
  await page.reload();
  await expect(page.locator('[data-id="trm-retry"] .fx-v')).toHaveText('4,100');
  expect(requests).toBeGreaterThan(failedRequests);
});



test('cross rates work with ARS as base and two central-bank currencies as quotes', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'cross-rates', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'ARS', symbols: ['USD', 'RUB', 'COP', 'EUR'], cbr: true, bcra: true, banrep: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://api.bcra.gob.ar/**', route => route.fulfill({ json: { status: 200, results: [
    { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
    { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
  ] } }));
  await page.route('https://www.cbr.ru/scripts/XML_valFull.asp', route => route.fulfill({
    contentType: 'application/xml', body: '<Valuta><Item ID="R01235"><ISO_Char_Code>USD</ISO_Char_Code></Item></Valuta>',
  }));
  await page.route('https://www.cbr.ru/scripts/XML_dynamic.asp**', route => route.fulfill({
    contentType: 'application/xml', body: '<ValCurs><Record Date="12.11.2026"><Nominal>1</Nominal><Value>90,00</Value></Record><Record Date="13.11.2026"><Nominal>1</Nominal><Value>92,00</Value></Record></ValCurs>',
  }));
  await page.route('https://totoro.banrep.gov.co/sdmx/rest/data/**', route => route.fulfill({
    contentType: 'text/csv', body: 'TIME_PERIOD,OBS_VALUE\n2026-11-12,4000\n',
  }));
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({ json: { rates: {
    '2026-11-12': { EUR: 0.92 }, '2026-11-13': { EUR: 0.93 },
  } } }));
  await page.goto('/panel/');
  const rows = page.locator('[data-id="cross-rates"] .fx-i');
  await expect(rows).toHaveCount(4);
  await expect(rows.filter({ hasText: 'USD' }).locator('.fx-v')).toHaveText('0.0006803');
  await expect(rows.filter({ hasText: 'COP' }).locator('.fx-v')).not.toHaveText('—');
  await expect(rows.filter({ hasText: 'RUB' }).locator('.fx-v')).not.toHaveText('—');
  await expect(rows.filter({ hasText: 'EUR' }).locator('.fx-v')).not.toHaveText('—');
  await expect(page.locator('[data-id="cross-rates"] .w-sub')).toContainText('BCRA · 2026-11-13 + TRM · 2026-11-12');
});


test('USD stays available for cached provider observations older than the current request window', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-12-15T12:00:00'));
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'stale-usd-history', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://api.bcra.gob.ar/**', route => route.fulfill({
    json: { status: 200, results: [
      { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
      { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
    ] },
  }));
  await page.goto('/panel/');
  const row = page.locator('[data-id="stale-usd-history"] .fx-i');
  await expect(row).toHaveCount(1);
  await expect(row.locator('.fx-v')).toHaveText('1,470');
  await expect(row.locator('.chg')).toContainText('5.00%');
});
test('empty HTTP 200 provider histories are rejected and retried after reload', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'empty-history-retry', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS', 'COP'], bcra: true, banrep: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  let allowSuccess = false;
  let bcraRequests = 0, banrepRequests = 0;
  await page.route('https://api.bcra.gob.ar/**', route => {
    bcraRequests++;
    return route.fulfill({ json: allowSuccess ? { status: 200, results: [
      { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
      { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
    ] } : { status: 200, results: [] } });
  });
  await page.route('https://totoro.banrep.gov.co/sdmx/rest/data/**', route => {
    banrepRequests++;
    return route.fulfill({
      contentType: 'application/vnd.sdmx.data+csv',
      body: allowSuccess ? 'TIME_PERIOD,OBS_VALUE\n2026-11-12,4000\n2026-11-13,4100\n' : 'TIME_PERIOD,OBS_VALUE\n',
    });
  });
  const bcraFinished = page.waitForEvent('requestfinished', request => request.url().startsWith('https://api.bcra.gob.ar/'));
  const banrepFinished = page.waitForEvent('requestfinished', request => request.url().startsWith('https://totoro.banrep.gov.co/'));
  await page.goto('/panel/');
  await Promise.all([bcraFinished, banrepFinished]);
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(resolve)));
  const rows = page.locator('[data-id="empty-history-retry"] .fx-i');
  await expect(rows).toHaveCount(2);
  await expect(rows.filter({ hasText: 'ARS' }).locator('.fx-v')).toHaveText('—');
  await expect(rows.filter({ hasText: 'COP' }).locator('.fx-v')).toHaveText('—');
  expect(bcraRequests).toBeGreaterThan(0);
  expect(banrepRequests).toBeGreaterThan(0);

  allowSuccess = true;
  await page.reload();
  await expect(rows.filter({ hasText: 'ARS' }).locator('.fx-v')).toHaveText('1,470');
  await expect(rows.filter({ hasText: 'COP' }).locator('.fx-v')).toHaveText('4,100');
  expect(bcraRequests).toBeGreaterThan(1);
  expect(banrepRequests).toBeGreaterThan(1);
});
test('a stale optional provider is retried even when another currency has fresh data', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'stale-provider-retry', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['ARS', 'EUR'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
    localStorage.setItem('nc:fx:bcra:USD', JSON.stringify({
      day: '2026-11-13',
      data: { status: 200, results: [
        { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
        { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
      ] },
    }));
  }, config);
  let bcraRequests = 0;
  await page.route('https://api.bcra.gob.ar/**', route => {
    bcraRequests++;
    if (bcraRequests === 1) return route.fulfill({ status: 503, body: 'temporary failure' });
    return route.fulfill({ json: { status: 200, results: [
      { fecha: '2026-11-14', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1500 }] },
    ] } });
  });
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({ json: { rates: {
    '2026-11-12': { EUR: 0.90 }, '2026-11-13': { EUR: 0.91 },
  } } }));
  await page.goto('/panel/');
  const rows = page.locator('[data-id="stale-provider-retry"] .fx-i');
  await expect(rows.filter({ hasText: 'ARS' }).locator('.fx-v')).toHaveText('1,470');
  await expect(rows.filter({ hasText: 'EUR' }).locator('.fx-v')).not.toHaveText('—');
  expect(bcraRequests).toBe(1);

  await page.clock.runFor(61_000);
  await expect.poll(() => bcraRequests).toBeGreaterThan(1);
  await expect(rows.filter({ hasText: 'ARS' }).locator('.fx-v')).toHaveText('1,500');
});
test('offline upgrade falls back to the legacy base-currency cache without changing its meaning', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'legacy-base-cache', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'EUR', symbols: ['TRY', 'USD', 'GBP'] } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
    localStorage.setItem('nc:fx:EUR:TRY,USD,GBP', JSON.stringify({
      at: Date.now() - 2 * 60 * 60_000,
      data: { rates: {
        '2026-11-12': { TRY: 34, USD: 1.05, GBP: 0.84 },
        '2026-11-13': { TRY: 35, USD: 1.06, GBP: 0.85 },
      } },
    }));
  }, config);
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({ status: 503, body: 'offline' }));
  await page.goto('/panel/');
  const rows = page.locator('[data-id="legacy-base-cache"] .fx-i');
  await expect(rows).toHaveCount(3);
  await expect(rows.filter({ hasText: 'TRY' }).locator('.fx-v')).toHaveText('35.00');
  await expect(rows.filter({ hasText: 'USD' }).locator('.fx-v')).toHaveText('1.060');
  await expect(rows.filter({ hasText: 'GBP' }).locator('.fx-v')).toHaveText('0.8500');
});

test('offline upgrade keeps a legacy cache that has no USD quote', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'legacy-gbp-cache', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6, options: { base: 'EUR', symbols: ['GBP'] } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
    localStorage.setItem('nc:fx:EUR:GBP', JSON.stringify({
      at: Date.now() - 2 * 60 * 60_000,
      data: { rates: { '2026-11-12': { GBP: 0.84 }, '2026-11-13': { GBP: 0.85 } } },
    }));
  }, config);
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({ status: 503, body: 'offline' }));
  await page.goto('/panel/');
  const rows = page.locator('[data-id="legacy-gbp-cache"] .fx-i');
  await expect(rows).toHaveCount(1);
  await expect(rows.filter({ hasText: 'GBP' }).locator('.fx-v')).toHaveText('0.8500');
});

test('TRM history refreshes after one hour instead of remaining cached for the whole day', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'trm-hourly-refresh', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'USD', symbols: ['COP'], banrep: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  let requests = 0;
  await page.route('https://totoro.banrep.gov.co/sdmx/rest/data/**', route => {
    requests++;
    const latest = requests === 1 ? 4100 : 4200;
    return route.fulfill({
      contentType: 'application/vnd.sdmx.data+csv',
      body: `TIME_PERIOD,OBS_VALUE\n2026-11-12,4000\n2026-11-13,${latest}\n`,
    });
  });
  await page.goto('/panel/');
  const row = page.locator('[data-id="trm-hourly-refresh"] .fx-i');
  await expect(row.locator('.fx-v')).toHaveText('4,100');
  expect(requests).toBe(1);

  await page.clock.setFixedTime(new Date('2026-11-14T13:01:00'));
  await page.reload();
  await expect(row.locator('.fx-v')).toHaveText('4,200');
  expect(requests).toBe(2);
});

test('exchange keeps its initial view until all requested rate sources have settled', async ({ page }) => {
  const config = JSON.stringify({
    night: { enabled: false }, rules: [], shortcuts: [],
    pages: [{ id: 'atomic-exchange-render', title: 'Exchange', widgets: [
      { id: 'rates', type: 'exchange', x: 0, y: 0, w: 12, h: 6,
        options: { base: 'ARS', symbols: ['USD', 'EUR'], bcra: true } },
    ] }],
  });
  await page.addInitScript((value) => {
    localStorage.setItem('cfg', value);
    localStorage.setItem('pb-demo-config', value);
  }, config);
  await page.route('https://api.frankfurter.dev/**', route => route.fulfill({
    json: { rates: { '2026-11-12': { EUR: 0.90 }, '2026-11-13': { EUR: 0.91 } } },
  }));

  let releaseBcra;
  let signalBcraStarted;
  const bcraGate = new Promise(resolve => { releaseBcra = resolve; });
  const bcraStarted = new Promise(resolve => { signalBcraStarted = resolve; });
  await page.route('https://api.bcra.gob.ar/**', async route => {
    signalBcraStarted();
    await bcraGate;
    await route.fulfill({ json: { status: 200, results: [
      { fecha: '2026-11-12', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1400 }] },
      { fecha: '2026-11-13', detalle: [{ codigoMoneda: 'USD', tipoCotizacion: 1470 }] },
    ] } });
  });

  await page.goto('/panel/');
  await bcraStarted;
  const rows = page.locator('[data-id="atomic-exchange-render"] .fx-i');
  await expect(rows).toHaveCount(0);
  releaseBcra();
  await expect(rows).toHaveCount(2);
  await expect(rows.filter({ hasText: 'USD' }).locator('.fx-v')).toHaveText('0.0006803');
  await expect(rows.filter({ hasText: 'EUR' }).locator('.fx-v')).not.toHaveText('—');
});
