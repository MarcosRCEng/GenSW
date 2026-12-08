import { useEffect, useId, useRef, useState, type ChangeEvent } from 'react'

const imageTypes = ['image/jpeg', 'image/png', 'image/webp']
const pickerClass = 'button-secondary cursor-pointer focus-within:ring-2 focus-within:ring-emerald-600 focus-within:ring-offset-2'

export function EggFieldSheetPreview() {
  const formatId = useId()
  const filePicker = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    if (!file) {
      setPreview(null)
      return
    }
    const url = URL.createObjectURL(file)
    setPreview(url)
    return () => URL.revokeObjectURL(url)
  }, [file])

  function selectPhoto(event: ChangeEvent<HTMLInputElement>) {
    const selected = event.currentTarget.files?.[0]
    event.currentTarget.value = ''
    if (!selected) return
    if (!imageTypes.includes(selected.type) || !selected.size) {
      setError('Selecione uma foto em JPEG, PNG ou WebP.')
      return
    }
    setFile(selected)
    setError('')
  }

  function removePhoto() {
    setFile(null)
    setError('')
    filePicker.current?.focus()
  }

  return <details className="mt-4 space-y-3 rounded-lg border border-slate-200 bg-slate-50 p-3 text-sm">
    <summary className="cursor-pointer font-semibold text-emerald-800">Conferir ficha de campo por foto</summary>
    <p>Confirme o código do animal na ficha. Digite os dados da postura nos campos abaixo e confira os valores antes de salvar.</p>
    <p id={formatId} className="text-slate-600">JPEG, PNG ou WebP. A prévia da foto fica nesta tela.</p>
    <div className="flex flex-wrap gap-2">
      <label className={pickerClass}>Tirar foto
        <input className="sr-only" type="file" accept={imageTypes.join(',')} capture="environment" aria-describedby={formatId} onChange={selectPhoto} />
      </label>
      <label className={pickerClass}>Escolher imagem
        <input ref={filePicker} className="sr-only" type="file" accept={imageTypes.join(',')} aria-describedby={formatId} onChange={selectPhoto} />
      </label>
      {preview && <button className="button-secondary" type="button" onClick={removePhoto}>Remover foto</button>}
    </div>
    {error && <p role="alert" className="text-red-700">{error}</p>}
    {preview && <img className="mx-auto block h-auto max-h-[70vh] max-w-full rounded-lg object-contain"
      src={preview} alt="Foto da ficha de campo"
      onError={() => { setFile(null); setError('Não foi possível abrir a foto. Escolha outra imagem.') }} />}
  </details>
}
