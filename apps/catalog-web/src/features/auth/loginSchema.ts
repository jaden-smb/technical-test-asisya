import { z } from 'zod';

export const loginSchema = z.object({
  username: z.string().trim().min(1, 'El usuario es obligatorio.').max(64, 'Máximo 64 caracteres.'),
  password: z.string().min(1, 'La contraseña es obligatoria.').max(128, 'Máximo 128 caracteres.'),
});

export type LoginFormValues = z.infer<typeof loginSchema>;
