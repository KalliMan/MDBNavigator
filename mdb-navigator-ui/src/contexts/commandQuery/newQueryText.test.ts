import { describe, expect, it } from 'vitest'
import { sqlDialect } from '../../models/connect/sqlDialect'
import { ServerType } from '../../types/serverTypeOptions'
import { newQueryText } from './newQueryText'

const postgres = sqlDialect(ServerType.PostgreSQL)
const mysql = sqlDialect(ServerType.MySQL)

describe('newQueryText', () => {
  it('names the schema where the server type has schemas', () => {
    expect(newQueryText(postgres, 'public')).toBe('SELECT * FROM public.{TableName}')
  })

  it('leaves a placeholder when no schema is known', () => {
    expect(newQueryText(postgres, '')).toBe('SELECT * FROM {Schema}.{TableName}')
  })

  it('is only the table where a database has no schemas inside it', () => {
    expect(newQueryText(mysql, 'sakila')).toBe('SELECT * FROM {TableName}')
    expect(newQueryText(mysql, '')).toBe('SELECT * FROM {TableName}')
  })

  it('is a find on MongoDB', () => {
    expect(newQueryText(sqlDialect(ServerType.MongoDB), 'sakila')).toBe('db.{collection}.find({})')
  })
})
