import { useEffect, useEffectEvent, useState, type RefObject } from 'react';
import { NavigationType, useLocation, useNavigationType } from 'react-router';
import type { Category } from '@/features/categories/categoryTypes';
import type { ProductQuery } from '../types/productTypes';
import { isPriceRangeInvalid } from '../utils/productQuery';

export const SEARCH_DEBOUNCE_MS = 400;

interface ProductFiltersProps {
  query: ProductQuery;
  categories: Category[];
  onChange: (changes: Partial<ProductQuery>) => void;
  onClear: () => void;
  flushRef: RefObject<(() => Partial<ProductQuery>) | null>;
}

export function ProductFilters({ query, categories, onChange, onClear, flushRef }: ProductFiltersProps) {
  const { key: locationKey } = useLocation();
  const navigationType = useNavigationType();
  const [draft, setDraft] = useState<{
    locationKey: string;
    search: string;
    minPrice: string;
    maxPrice: string;
    submitted: boolean;
  } | null>(null);

  if (draft && draft.locationKey !== locationKey) {
    setDraft(draft.submitted && navigationType === NavigationType.Push
      ? { ...draft, locationKey, submitted: false }
      : null);
  }
  const search = draft?.search ?? query.search ?? '';
  const minPrice = draft?.minPrice ?? query.minPrice?.toString() ?? '';
  const maxPrice = draft?.maxPrice ?? query.maxPrice?.toString() ?? '';
  const edit = (field: 'search' | 'minPrice' | 'maxPrice', value: string) => {
    setDraft({ locationKey, search, minPrice, maxPrice, [field]: value, submitted: false });
  };

  const nextSearch = search.trim() || undefined;
  const nextMinPrice = minPrice === '' ? undefined : Number(minPrice);
  const nextMaxPrice = maxPrice === '' ? undefined : Number(maxPrice);
  const minPriceInvalid = nextMinPrice !== undefined && (!Number.isFinite(nextMinPrice) || nextMinPrice < 0);
  const maxPriceInvalid = nextMaxPrice !== undefined && (!Number.isFinite(nextMaxPrice) || nextMaxPrice < 0);
  const priceRangeInvalid = !minPriceInvalid && !maxPriceInvalid && isPriceRangeInvalid(nextMinPrice, nextMaxPrice);
  const pricesInvalid = minPriceInvalid || maxPriceInvalid || priceRangeInvalid;
  const hasPendingChanges = nextSearch !== query.search || nextMinPrice !== query.minPrice || nextMaxPrice !== query.maxPrice;

  const submit = (changes: Partial<ProductQuery> = {}) => {
    if (draft) setDraft({ ...draft, submitted: true });
    onChange({
      search: nextSearch,
      ...(pricesInvalid ? {} : { minPrice: nextMinPrice, maxPrice: nextMaxPrice }),
      ...changes,
    });
  };

  const flush = (): Partial<ProductQuery> => {
    if (!draft || draft.submitted || !hasPendingChanges) return {};
    setDraft({ ...draft, submitted: true });
    return {
      search: nextSearch,
      ...(pricesInvalid ? {} : { minPrice: nextMinPrice, maxPrice: nextMaxPrice }),
    };
  };

  useEffect(() => {
    flushRef.current = flush;
    return () => { flushRef.current = null; };
  });

  const commit = useEffectEvent((input: NonNullable<typeof draft>) => {
    if (input === draft && !pricesInvalid && hasPendingChanges) submit();
  });

  useEffect(() => {
    if (!draft || draft.submitted || pricesInvalid || !hasPendingChanges) return;
    const timer = setTimeout(() => { commit(draft); }, SEARCH_DEBOUNCE_MS);
    return () => { clearTimeout(timer); };
  }, [draft, pricesInvalid, hasPendingChanges]);

  const clear = () => {
    setDraft(null);
    onClear();
  };

  return (
    <form className="filters" role="search" aria-label="Filtros de productos" onSubmit={(event) => { event.preventDefault(); }}>
      <div className="field grow">
        <label htmlFor="filter-search">Buscar por nombre</label>
        <input id="filter-search" type="search" placeholder="Ej. PowerEdge" value={search} maxLength={100} onChange={(e) => { edit('search', e.target.value); }} />
      </div>
      <div className="field">
        <label htmlFor="filter-category">Categoría</label>
        <select
          id="filter-category"
          value={query.categoryId ?? ''}
          onChange={(e) => { submit({ categoryId: e.target.value ? Number(e.target.value) : undefined }); }}
        >
          <option value="">Todas</option>
          {categories.map((category) => (
            <option key={category.categoryId} value={category.categoryId}>
              {category.categoryName}
            </option>
          ))}
        </select>
      </div>
      <div className="field">
        <label htmlFor="filter-status">Estado</label>
        <select
          id="filter-status"
          value={query.discontinued === undefined ? '' : String(query.discontinued)}
          onChange={(e) => { submit({ discontinued: e.target.value === '' ? undefined : e.target.value === 'true' }); }}
        >
          <option value="">Todos</option>
          <option value="false">Activos</option>
          <option value="true">Descontinuados</option>
        </select>
      </div>
      <div className="field narrow">
        <label htmlFor="filter-min-price">Precio mínimo</label>
        <input id="filter-min-price" type="number" min="0" step="0.01" inputMode="decimal" value={minPrice} onChange={(e) => { edit('minPrice', e.target.value); }} aria-invalid={minPriceInvalid || priceRangeInvalid || undefined} aria-describedby={minPriceInvalid || priceRangeInvalid ? 'price-range-error' : undefined} />
      </div>
      <div className="field narrow">
        <label htmlFor="filter-max-price">Precio máximo</label>
        <input id="filter-max-price" type="number" min="0" step="0.01" inputMode="decimal" value={maxPrice} onChange={(e) => { edit('maxPrice', e.target.value); }} aria-invalid={maxPriceInvalid || priceRangeInvalid || undefined} aria-describedby={maxPriceInvalid || priceRangeInvalid ? 'price-range-error' : undefined} />
      </div>
      <div className="field filters-actions">
        <button type="button" className="button" onClick={clear}>
          Limpiar filtros
        </button>
      </div>
      {pricesInvalid && (
        <p id="price-range-error" className="field-error full-row">
          {priceRangeInvalid ? 'El precio mínimo no puede ser mayor que el máximo.' : 'Los precios deben ser números mayores o iguales a 0.'}
        </p>
      )}
    </form>
  );
}
