import { z } from 'zod';

export const MAX_PICTURE_BYTES = 2 * 1024 * 1024;
export const ACCEPTED_PICTURE_TYPES = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'];

export const categorySchema = z.object({
  categoryName: z.string().trim().min(1, 'El nombre es obligatorio.').max(50, 'Máximo 50 caracteres.'),
  description: z.string().trim().max(500, 'Máximo 500 caracteres.'),
  picture: z
    .custom<FileList | undefined>()
    .refine((files) => !files?.[0] || ACCEPTED_PICTURE_TYPES.includes(files[0].type), 'Formato permitido: PNG, JPEG, GIF o WebP.')
    .refine((files) => !files?.[0] || files[0].size <= MAX_PICTURE_BYTES, 'La imagen no puede superar 2 MB.'),
});

export type CategoryFormValues = z.infer<typeof categorySchema>;
