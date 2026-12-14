export interface Category {
  categoryId: number;
  categoryName: string;
  description: string | null;
  pictureUrl: string | null;
}

export interface CreateCategoryRequest {
  categoryName: string;
  description: string | null;
  picture: string | null;
}
