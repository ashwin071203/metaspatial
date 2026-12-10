import { create } from 'zustand'
import { AnimatePresence, motion } from 'motion/react'
import { CheckCircle2, AlertTriangle, X, Info } from 'lucide-react'
import s from './ui.module.css'

type ToastTone = 'success' | 'error' | 'info'
interface Toast { id: number; tone: ToastTone; title: string; text?: string }
interface ToastStore { toasts: Toast[]; push: (t: Omit<Toast, 'id'>) => void; dismiss: (id: number) => void }

let seq = 0
export const useToasts = create<ToastStore>(set => ({
  toasts: [],
  push: t => {
    const id = ++seq
    set(st => ({ toasts: [...st.toasts.slice(-3), { ...t, id }] }))
    setTimeout(() => set(st => ({ toasts: st.toasts.filter(x => x.id !== id) })), t.tone === 'error' ? 7000 : 4500)
  },
  dismiss: id => set(st => ({ toasts: st.toasts.filter(x => x.id !== id) })),
}))

export const toast = {
  success: (title: string, text?: string) => useToasts.getState().push({ tone: 'success', title, text }),
  error: (title: string, text?: string) => useToasts.getState().push({ tone: 'error', title, text }),
  info: (title: string, text?: string) => useToasts.getState().push({ tone: 'info', title, text }),
}

const icons = {
  success: <CheckCircle2 size={16} color="var(--success)" />,
  error: <AlertTriangle size={16} color="var(--danger)" />,
  info: <Info size={16} color="var(--accent-300)" />,
}

export function Toaster() {
  const { toasts, dismiss } = useToasts()
  return (
    <div className={s.toaster} aria-live="polite" role="status">
      <AnimatePresence initial={false}>
        {toasts.map(t => (
          <motion.div key={t.id} className={s.toast} layout
            initial={{ opacity: 0, y: 12, scale: 0.98 }} animate={{ opacity: 1, y: 0, scale: 1 }} exit={{ opacity: 0, x: 24 }}
            transition={{ duration: 0.22, ease: [0.2, 0.8, 0.2, 1] }}>
            {icons[t.tone]}
            <div><div className={s.toastTitle}>{t.title}</div>{t.text && <div className={s.toastText}>{t.text}</div>}</div>
            <button className={s.toastClose} onClick={() => dismiss(t.id)} aria-label="Dismiss notification"><X size={14} /></button>
          </motion.div>
        ))}
      </AnimatePresence>
    </div>
  )
}
