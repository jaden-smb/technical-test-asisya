const currency = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'USD', minimumFractionDigits: 2 });
const integer = new Intl.NumberFormat('es-CO');

export const formatCurrency = (value: number): string => currency.format(value);

export const formatNumber = (value: number): string => integer.format(value);
