import React from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router-dom'
import App from './App.jsx'
import './styles.css'
import './dash.css'
import { VinaI18nProvider } from './vinacore-ui'

createRoot(document.getElementById('root')).render(
  <VinaI18nProvider>
    <BrowserRouter>
      <App />
    </BrowserRouter>
  </VinaI18nProvider>
)
