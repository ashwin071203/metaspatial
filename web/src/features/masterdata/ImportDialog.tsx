import { useState } from 'react'
import { CheckCircle2, Download, FileUp } from 'lucide-react'
import { errorMessage } from '@/lib/api'
import type { ImportKind, ImportResult } from '@/lib/types'
import { Button } from '@/components/ui'
import { Modal } from '@/components/ui/Modal'
import { toast } from '@/components/ui/toast'
import { FormError } from '@/features/auth/AuthLayout'
import { templateUrl, useImportCsv } from './api'
import s from './masterdata.module.css'

const MAX_BYTES = 2 * 1024 * 1024

/**
 * Upload a CSV: the server checks every row first (a dry run) and lists problems by spreadsheet row; importing saves
 * all rows or none.
 */
export function ImportDialog({ workspaceId, kind, base = 'master', onClose }: {
  workspaceId: string; kind: ImportKind; base?: 'master' | 'inventory'; onClose: () => void
}) {
  const run = useImportCsv(workspaceId, base)
  const [csv, setCsv] = useState('')
  const [fileName, setFileName] = useState<string | null>(null)
  const [checked, setChecked] = useState<ImportResult | null>(null)
  const [fileError, setFileError] = useState<string | null>(null)

  const load = async (file: File | undefined) => {
    setChecked(null)
    setFileError(null)
    if (!file) return
    if (file.size > MAX_BYTES) { setFileError('The file is larger than 2 MB; split it into smaller files.'); return }
    setFileName(file.name)
    setCsv(await file.text())
  }

  const check = () => run.mutate({ kind: kind.kind, csv, dryRun: true }, { onSuccess: r => setChecked(r) })
  const apply = () => run.mutate({ kind: kind.kind, csv, dryRun: false }, {
    onSuccess: r => {
      setChecked(r)
      if (r.applied) {
        toast.success(`${kind.label} imported`, base === 'inventory' ? `${r.rows} rows added to the stock ledger.` : `${r.created} created, ${r.updated} updated.`)
        onClose()
      }
    },
  })
  const clean = checked && checked.errors.length === 0

  return (
    <Modal open onOpenChange={o => { if (!o) onClose() }} title={`Import ${kind.label.toLowerCase()} from CSV`} width={720}
      description={base === 'inventory'
        ? <>{kind.description} Each row is added to the stock ledger. Every row is checked before anything is saved.</>
        : <>{kind.description} Rows are matched on <strong>{kind.matchedOn}</strong>: existing records are updated, new ones created. Every row is checked before anything is saved.</>}
      footer={<>
        <Button onClick={onClose}>Cancel</Button>
        {clean
          ? <Button variant="primary" onClick={apply} loading={run.isPending} icon={<CheckCircle2 size={14} />}>Import {checked.rows} rows</Button>
          : <Button variant="primary" onClick={check} loading={run.isPending} disabled={!csv.trim()}>Check file</Button>}
      </>}>
      <div className={s.importBody}>
        <div className={s.importRow}>
          <label className={s.file}>
            <FileUp size={15} />
            <span>{fileName ?? 'Choose a .csv file'}</span>
            <input type="file" accept=".csv,text/csv,text/plain" aria-label="CSV file" onChange={e => void load(e.target.files?.[0])} />
          </label>
          <a className={s.template} href={templateUrl(workspaceId, kind.kind, base)} download><Download size={14} /> Template</a>
        </div>
        <details className={s.columns}>
          <summary>Columns ({kind.columns.filter(c => c.required).length} required)</summary>
          <table>
            <tbody>
              {kind.columns.map(c => (
                <tr key={c.name}><td><code>{c.name}</code>{c.required && <em> required</em>}</td><td>{c.description}</td><td className={s.example}>{c.example}</td></tr>
              ))}
            </tbody>
          </table>
        </details>
        <textarea className={s.paste} aria-label="CSV content" spellCheck={false} rows={7} value={csv}
          placeholder={'…or paste the rows here, header first:\n' + kind.columns.map(c => c.name).join(',')}
          onChange={e => { setCsv(e.target.value); setChecked(null); setFileName(null) }} />
        {fileError && <FormError>{fileError}</FormError>}
        {run.error && <FormError>{errorMessage(run.error)}</FormError>}
        {checked && (checked.errors.length === 0 ? (
          <div className={s.ok} role="status">
            <CheckCircle2 size={16} /> {checked.rows} rows are valid: {checked.created} new, {checked.updated} to update. Nothing has been saved yet.
          </div>
        ) : (
          <div className={s.errors} role="alert">
            <strong>{checked.errors.length === 1 ? '1 problem' : `${checked.errors.length} problems`} — nothing was saved. Fix the file and check it again.</strong>
            <ul>{checked.errors.map((e, i) => <li key={i}><span>Row {e.row}</span>{e.message}</li>)}</ul>
          </div>
        ))}
      </div>
    </Modal>
  )
}
