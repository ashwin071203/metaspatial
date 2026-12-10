import type { ReactNode } from 'react'
import * as Dialog from '@radix-ui/react-dialog'
import { X } from 'lucide-react'
import s from './ui.module.css'

/** A centred dialog with a title, optional description, body and footer actions. Focus is trapped while open. */
export function Modal({ open, onOpenChange, title, description, children, footer, width = 460 }: {
  open: boolean; onOpenChange: (open: boolean) => void; title: string; description?: ReactNode; children?: ReactNode; footer?: ReactNode; width?: number
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className={s.modalOverlay} />
        <Dialog.Content className={s.modal} style={{ width: `min(${width}px, calc(100vw - 32px))` }}>
          <div className={s.modalHead}>
            <Dialog.Title className={s.modalTitle}>{title}</Dialog.Title>
            <Dialog.Close className={s.modalClose} aria-label="Close"><X size={16} /></Dialog.Close>
          </div>
          {description ? <Dialog.Description className={s.modalText}>{description}</Dialog.Description> : <Dialog.Description className="sr-only">{title}</Dialog.Description>}
          {children && <div className={s.modalBody}>{children}</div>}
          {footer && <div className={s.modalFoot}>{footer}</div>}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
