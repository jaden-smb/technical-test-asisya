import { useState } from 'react';
import { resolveApiUrl } from '@/shared/api/httpClient';

interface CategoryImageProps {
  pictureUrl: string | null;
  categoryName: string;
  size?: 'small' | 'large';
}

export function CategoryImage({ pictureUrl, categoryName, size = 'small' }: CategoryImageProps) {
  const [failed, setFailed] = useState(false);

  if (!pictureUrl || failed) {
    return (
      <div className={`category-image placeholder ${size}`} role="img" aria-label={`Sin imagen para ${categoryName}`}>
        {categoryName.slice(0, 1).toUpperCase()}
      </div>
    );
  }

  return (
    <img
      className={`category-image ${size}`}
      src={resolveApiUrl(pictureUrl)}
      alt={`Imagen de la categoría ${categoryName}`}
      loading="lazy"
      onError={() => {
        setFailed(true);
      }}
    />
  );
}
