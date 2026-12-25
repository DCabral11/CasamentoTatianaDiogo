# Fotografias num Google Drive pessoal (Gmail)

A aplicação pode enviar fotografias para a tua conta Gmail através de OAuth. Só um administrador liga a conta; os convidados continuam a enviar através do site, sem uma conta Google. O espaço utilizado é o da conta que autorizas.

## 1. Preparar o Google Cloud

1. Abre a [Google Cloud Console](https://console.cloud.google.com/) e cria ou escolhe um projeto.
2. Em **APIs e serviços → Biblioteca**, ativa **Google Drive API**.
3. Abre **Google Auth Platform** e configura a marca/apresentação da aplicação e o email de suporte. Em **Audience/Público**, escolhe **External/Externo**, para permitir a tua conta Gmail.
4. Em **Data Access/Acesso aos dados**, adiciona apenas `https://www.googleapis.com/auth/drive.file`. Esta permissão permite trabalhar com os ficheiros usados/criados pela aplicação, sem pedir acesso a todo o Drive.
5. Em **Clients/Clientes**, cria um cliente OAuth do tipo **Web application/Aplicação Web**.
6. Adiciona este **URI de redirecionamento autorizado**, exatamente:

   ```text
   https://casamentotatianadiogo.vercel.app/Admin/GoogleDrive/Callback
   ```

7. Guarda o **Client ID** e o **Client secret**. São credenciais OAuth; não uses o JSON nem o email de uma conta de serviço para esta ligação.

Se o consentimento estiver em **Testing/Teste**, adiciona o teu Gmail aos utilizadores de teste. Os refresh tokens de uma aplicação externa em teste expiram em sete dias para permissões do Drive. Para uma ligação duradoura, coloca a aplicação em **Production/Produção** e volta a autorizar. Os requisitos de apresentação/verificação que a Google mostrar devem ser concluídos na consola. A escolha de `drive.file` evita solicitar o âmbito restrito de acesso integral ao Drive.

Fontes: [OAuth Web Server](https://developers.google.com/identity/protocols/oauth2/web-server), [âmbitos do Drive](https://developers.google.com/workspace/drive/api/guides/api-specific-auth), [expiração dos refresh tokens](https://developers.google.com/identity/protocols/oauth2#expiration).

### Desbloquear o botão Publicar app

Se o botão estiver desativado e pedir dados de Branding, abre **Google Auth Platform → Branding** e preenche:

| Campo | Valor para este site |
| --- | --- |
| Nome da aplicação | `Casamento Tatiana & Diogo` |
| Email de suporte | `diogotita.casamento@gmail.com` |
| Página inicial | `https://casamentotatianadiogo.vercel.app/` |
| Política de privacidade | `https://casamentotatianadiogo.vercel.app/privacidade` |

Antes de indicar o endereço da política, revê o texto em `Views/Home/Privacy.cshtml`, publica esta versão do site e confirma que `/privacidade` abre sem login. A página descreve o tratamento implementado no projeto, incluindo a ausência de eliminação automática dos registos; os organizadores devem confirmar que o conteúdo corresponde às suas práticas. O contacto de suporte deve ser selecionável na tua conta Google; se usares outro, atualiza também a página.

Guarda Branding e volta a **Audience/Público → Publish app/Publicar app**. Segue os requisitos de verificação que a Google apresentar, incluindo verificação do domínio quando exigida. A página de privacidade está ligada no rodapé e tem um endereço diferente da página inicial, no mesmo domínio, conforme a [orientação Google](https://support.google.com/cloud/answer/13806988). Criar a página não garante a aprovação pela Google.

Depois de publicar o consentimento OAuth, volta às definições da galeria e autoriza novamente a conta para obter uma autorização fora do modo de teste.

## 2. Configurar o Vercel

Em **Project → Settings → Environment Variables**, configura para Production:

```text
GoogleDrive__OAuth__ClientId=<Client ID do cliente Web>
GoogleDrive__OAuth__ClientSecret=<Client secret do mesmo cliente>
GoogleDrive__OAuth__RedirectUri=https://casamentotatianadiogo.vercel.app/Admin/GoogleDrive/Callback
```

Publica estas alterações e faz um novo deploy para aplicar as variáveis. A ligação deve ser iniciada pelo mesmo endereço/domínio do callback configurado. Para domínio próprio, atualiza os dois locais (Google e Vercel) e inicia sessão nesse domínio. Para desenvolvimento, usa um cliente separado e um callback HTTPS local ou HTTP em localhost, com o mesmo caminho.

## 3. Ligar a conta e preparar a pasta

1. Abre o site e entra como administrador.
2. Abre **Definições da galeria → Google Drive pessoal → Ligar conta Google**.
3. Escolhe o Gmail onde queres receber as fotografias e concede a permissão solicitada.
4. De volta ao site, clica em **Preparar pasta de fotografias**.
5. A aplicação cria (ou reutiliza) a pasta **Fotografias do casamento** em **O meu disco** e preenche automaticamente o ID de destino.
6. Confirma as datas de abertura/fecho, tamanho e formatos permitidos. Ativa **Permitir envio de fotografias** e guarda as definições.
7. Envia uma fotografia pequena através da página pública e confirma a sua presença na pasta do teu Drive.

A pasta fica privada. Podes mudar o nome ou movê-la dentro do teu Drive sem mudar o ID. O botão de preparação reutiliza a pasta que a aplicação criou, inclusive depois de lhe mudares o nome. Se ligares outra conta, prepara a pasta novamente antes de reativares os envios nessa conta.

O âmbito `drive.file` não dá acesso automático a uma pasta arbitrária criada fora da aplicação. Usa a pasta preparada pelo site; colar outro ID, por si só, não concede acesso. Uma pasta já autorizada à aplicação pode continuar a ser configurada no campo do ID, que é validado ao ativar os envios.

## Acesso e armazenamento

Os tokens são guardados no servidor, cifrados com ASP.NET Core Data Protection, na tabela de tokens do Identity que já existe. Não é necessária uma migração. As chaves de Data Protection devem manter-se persistentes; o Vercel já as guarda na base de dados da aplicação. Os tokens não são devolvidos às páginas nem disponibilizados aos convidados. A biblioteca oficial Google renova o acesso e a aplicação persiste eventuais novos refresh tokens, incluindo entre instâncias do Vercel.

**Desligar conta Google** retira as credenciais guardadas da aplicação e impede novos envios através dessa ligação; não elimina a pasta nem as fotografias. Para retirar também o consentimento na Google, usa [as ligações a aplicações da tua conta](https://myaccount.google.com/connections). Se revogares o consentimento ou o acesso expirar, volta a ligar a conta na administração.

Sem cliente OAuth configurado, a alternativa anterior com conta de serviço e Drive partilhado do Workspace continua disponível através de `GoogleDrive__CredentialsBase64`, `GoogleDrive__CredentialsJson` ou `GoogleDrive__CredentialsPath`. Quando existe configuração OAuth, a aplicação usa essa ligação e exige que a conta pessoal esteja autorizada.
